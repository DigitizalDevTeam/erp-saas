using ErpPos.Identity.Contracts;
using ErpPos.Identity.Domain;
using ErpPos.Platform.Data;
using ErpPos.Platform.Data.Platform;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Identity.Application;

/// <summary>Creates the roles and the first admin during first-run setup.</summary>
public sealed class IdentitySetupService(ErpPosDbContext db, SecretHasher hasher)
{
    public Task<bool> HasUsersAsync(CancellationToken cancellationToken = default) =>
        db.Set<User>().IgnoreQueryFilters().AnyAsync(cancellationToken);

    /// <summary>Seeds the system roles, creates the admin with access to the first branch, returns the recovery key (shown once).</summary>
    public async Task<string> CreateFirstAdminAsync(
        Guid companyId, Guid branchId, string adminName, string pin, string language,
        CancellationToken cancellationToken = default)
    {
        var roles = SystemRoles.All.Select(r => new Role(r.Code, r.Name, isSystem: true) { CompanyId = companyId }).ToList();
        db.AddRange(roles);

        var admin = new User(adminName, hasher.Hash(pin)) { CompanyId = companyId, Language = language };
        db.Add(admin);
        db.Add(new UserRole { UserId = admin.Id, RoleId = roles.Single(r => r.Code == SystemRoles.Admin).Id });
        db.Add(new UserBranch { UserId = admin.Id, BranchId = branchId, IsDefault = true });

        var recoveryKey = RecoveryKeyGenerator.Create();
        db.Add(new RecoveryKey(hasher.Hash(RecoveryKeyGenerator.Normalize(recoveryKey))) { CompanyId = companyId });

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return recoveryKey;
    }
}

/// <summary>Login screen: user tiles and PIN login (LOGIN-POS-SECURITY §3.1).</summary>
public sealed class LoginService(
    ErpPosDbContext db, SecretHasher hasher, ITokenIssuer tokens, IClock clock, PermissionService permissions,
    IAuditLog? audit = null, INotifier? notifier = null)
{
    /// <summary>Active users shown on the login screen; filtered to a branch when given.</summary>
    public async Task<IReadOnlyList<LoginTile>> GetTilesAsync(Guid? branchId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow.UtcDateTime;
        var users = db.Set<User>().Where(u => u.IsActive && u.ShowOnLogin);
        if (branchId is { } b)
        {
            users = users.Where(u => db.Set<UserBranch>().Any(ub => ub.UserId == u.Id && ub.BranchId == b));
        }

        var rows = await users
            .OrderByDescending(u => u.LastLoginAtUtc)
            .ThenBy(u => u.DisplayName)
            .Select(u => new
            {
                u.Id,
                u.DisplayName,
                u.Initials,
                u.LockedUntilUtc,
                Role = db.Set<UserRole>().Where(ur => ur.UserId == u.Id)
                    .Join(db.Set<Role>(), ur => ur.RoleId, r => r.Id, (ur, r) => r.Name)
                    .FirstOrDefault(),
                RoleCode = db.Set<UserRole>().Where(ur => ur.UserId == u.Id)
                    .Join(db.Set<Role>(), ur => ur.RoleId, r => r.Id, (ur, r) => r.Code)
                    .FirstOrDefault(),
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return rows
            .Select(r => new LoginTile(r.Id, r.DisplayName, r.Initials, r.Role ?? string.Empty,
                r.LockedUntilUtc is { } until && until > now, r.RoleCode ?? string.Empty))
            .ToList();
    }

    /// <summary>
    /// The logged-in user re-enters their PIN before a dangerous action (restore). Wrong PINs count
    /// towards the lockout like a login. Returns null when correct, else "pin.wrong" / "user.locked".
    /// </summary>
    public async Task<string?> ConfirmPinAsync(Guid userId, string? pin, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow.UtcDateTime;
        var user = await db.Set<User>().FirstOrDefaultAsync(u => u.Id == userId && u.IsActive, cancellationToken).ConfigureAwait(false);
        if (user is null || user.IsLocked(now))
        {
            return "user.locked";
        }

        if (hasher.Verify(user.PinHash, pin ?? string.Empty))
        {
            return null;
        }

        user.RegisterFailedAttempt(now);
        audit?.Add("identity", user.IsLocked(now) ? "login.locked" : "login.failed", user.DisplayName, new { purpose = "confirm" }, nameof(User), user.Id);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return user.IsLocked(now) ? "user.locked" : "pin.wrong";
    }

    public async Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await db.Set<User>().FirstOrDefaultAsync(u => u.Id == request.UserId, cancellationToken)
            .ConfigureAwait(false);
        return await LoginAsync(user, u => hasher.Verify(u.PinHash, request.Pin ?? string.Empty), "pin.wrong", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// E-mail and password of an ERP SaaS user, checked against the hash downloaded from ERP SaaS,
    /// so it works without internet. Same lock-out as the PIN.
    /// </summary>
    public async Task<LoginResult> PasswordLoginAsync(PasswordLoginRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
        if (email.Length == 0)
        {
            return LoginResult.Failed("password.wrong");
        }

        var user = await db.Set<User>().FirstOrDefaultAsync(u => u.Email == email && u.PasswordHash != null, cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            // No ERP SaaS account on this server at all: it isn't connected (or hasn't downloaded yet).
            // Says nothing about which e-mails exist.
            var anyAccounts = await db.Set<User>().AnyAsync(u => u.PasswordHash != null, cancellationToken).ConfigureAwait(false);
            return LoginResult.Failed(anyAccounts ? "password.wrong" : "password.not_synced");
        }

        return await LoginAsync(user, u => hasher.Verify(u.PasswordHash!, request.Password ?? string.Empty), "password.wrong", cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<LoginResult> LoginAsync(User? user, Func<User, bool> verify, string wrongCode, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow.UtcDateTime;
        if (user is null || !user.IsActive)
        {
            return LoginResult.Failed("user.inactive");
        }

        if (user.IsLocked(now))
        {
            return LoginResult.Failed("user.locked", new DateTimeOffset(user.LockedUntilUtc!.Value, TimeSpan.Zero));
        }

        if (!verify(user))
        {
            user.RegisterFailedAttempt(now);
            var locked = user.IsLocked(now);
            audit?.Add("identity", locked ? "login.locked" : "login.failed", user.DisplayName,
                new { user.FailedAttempts, lockedUntilUtc = user.LockedUntilUtc }, nameof(User), user.Id, user.Id);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            if (!locked)
            {
                return LoginResult.Failed(wrongCode);
            }

            if (notifier is not null)
            {
                await notifier.NotifyPermissionAsync("users.manage",
                    new NotificationMessage("user.locked", "Notify_user_locked", user.DisplayName, "users"), cancellationToken).ConfigureAwait(false);
            }

            return LoginResult.Failed("user.locked", new DateTimeOffset(user.LockedUntilUtc!.Value, TimeSpan.Zero));
        }

        user.RegisterSuccessfulLogin(now);
        audit?.Add("identity", "login", user.DisplayName, null, nameof(User), user.Id, user.Id);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var roles = await db.Set<UserRole>().Where(ur => ur.UserId == user.Id)
            .Join(db.Set<Role>(), ur => ur.RoleId, r => r.Id, (ur, r) => r.Code)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var (token, expires) = tokens.Issue(user.Id, user.DisplayName, roles);
        var granted = await permissions.GetUserPermissionsAsync(user.Id, cancellationToken).ConfigureAwait(false);
        return new LoginResult(true, token, expires, user.Id, user.DisplayName, user.Language, user.MustChangePin, null, null, roles, granted);
    }
}

public static class IdentityApplicationRegistration
{
    public static IServiceCollection AddIdentityApplication(this IServiceCollection services)
    {
        services.AddSingleton<SecretHasher>();
        services.AddSingleton<PairingCodeStore>();
        services.AddSingleton<DeviceKeyCache>();
        services.AddScoped<DeviceService>();
        services.AddScoped<UserAdminService>();
        services.AddScoped<PermissionService>();
        services.AddScoped<IdentitySetupService>();
        services.AddScoped<LoginService>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudImporter, UserCloudImporter>();
        services.AddScoped<ErpPos.Platform.Data.Platform.INotificationAudience, NotificationAudience>();
        return services;
    }
}
