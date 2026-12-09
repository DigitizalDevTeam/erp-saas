using ErpPos.Identity.Contracts;
using ErpPos.Identity.Domain;
using ErpPos.Platform.Data;
using ErpPos.Platform.Data.Platform;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Identity.Application;

/// <summary>
/// Users screen (admin): create users (no sign-up exists), roles, branch access, temporary PINs,
/// unlock and deactivate. Also the user's own PIN change and the admin recovery (LOGIN-POS-SECURITY §3.3).
/// </summary>
public sealed class UserAdminService(ErpPosDbContext db, SecretHasher hasher, IClock clock, IAuditLog? audit = null, INotifier? notifier = null)
{
    public async Task<IReadOnlyList<RoleSummary>> ListRolesAsync(CancellationToken ct = default) =>
        await db.Set<Role>().OrderBy(r => r.Name)
            .Select(r => new RoleSummary(r.Id, r.Code, r.Name))
            .ToListAsync(ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<UserSummary>> ListUsersAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow.UtcDateTime;
        var users = await db.Set<User>().OrderBy(u => u.DisplayName).ToListAsync(ct).ConfigureAwait(false);
        var roles = await db.Set<UserRole>()
            .Join(db.Set<Role>(), ur => ur.RoleId, r => r.Id, (ur, r) => new { ur.UserId, r.Code, r.Name })
            .ToListAsync(ct).ConfigureAwait(false);
        var branches = await db.Set<UserBranch>().ToListAsync(ct).ConfigureAwait(false);

        return users.Select(u =>
        {
            var role = roles.FirstOrDefault(r => r.UserId == u.Id);
            return new UserSummary(
                u.Id, u.DisplayName, u.Initials, role?.Code ?? string.Empty, role?.Name ?? string.Empty,
                branches.Where(b => b.UserId == u.Id).Select(b => b.BranchId).ToList(),
                u.IsActive, u.ShowOnLogin, u.IsLocked(now), u.MustChangePin, u.Language,
                u.LastLoginAtUtc is { } last ? new DateTimeOffset(last, TimeSpan.Zero) : null);
        }).ToList();
    }

    public async Task<CommandResult> CreateAsync(SaveUserRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var check = Validate(request, isNew: true);
        if (check is not null)
        {
            return check;
        }

        var role = await FindRoleAsync(request.RoleCode, ct).ConfigureAwait(false);
        if (role is null)
        {
            return CommandResult.Fail("user.role", "Choose a role.");
        }

        var user = new User(request.DisplayName, hasher.Hash(request.TemporaryPin!))
        {
            IsActive = request.IsActive,
            ShowOnLogin = request.ShowOnLogin,
            Language = NormalizeLanguage(request.Language),
            CompanyId = role.CompanyId,
        };
        user.SetPinHash(user.PinHash, mustChange: true, clock.UtcNow.UtcDateTime);

        db.Add(user);
        db.Add(new UserRole { UserId = user.Id, RoleId = role.Id });
        AddBranches(user.Id, request.BranchIds);
        audit?.Add("identity", "user.access", user.DisplayName, new { role = role.Code, branches = request.BranchIds }, nameof(User), user.Id);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return CommandResult.Ok(user.Id);
    }

    public async Task<CommandResult> UpdateAsync(Guid userId, SaveUserRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var check = Validate(request, isNew: false);
        if (check is not null)
        {
            return check;
        }

        var user = await db.Set<User>().FirstOrDefaultAsync(u => u.Id == userId, ct).ConfigureAwait(false);
        var role = await FindRoleAsync(request.RoleCode, ct).ConfigureAwait(false);
        if (user is null || role is null)
        {
            return CommandResult.Fail("user.not_found", "User or role not found.");
        }

        // Never leave the company without an active admin.
        var losesAdmin = (!request.IsActive || role.Code != SystemRoles.Admin) && await IsAdminAsync(userId, ct).ConfigureAwait(false);
        if (losesAdmin && await ActiveAdminCountAsync(ct).ConfigureAwait(false) <= 1)
        {
            return CommandResult.Fail("user.last_admin", "This is the only active admin. Make another user admin first.");
        }

        user.Rename(request.DisplayName);
        user.IsActive = request.IsActive;
        user.ShowOnLogin = request.ShowOnLogin;
        user.Language = NormalizeLanguage(request.Language);

        db.RemoveRange(db.Set<UserRole>().Where(ur => ur.UserId == userId));
        db.Add(new UserRole { UserId = userId, RoleId = role.Id });
        db.RemoveRange(db.Set<UserBranch>().Where(ub => ub.UserId == userId));
        AddBranches(userId, request.BranchIds);

        if (!string.IsNullOrEmpty(request.TemporaryPin))
        {
            user.SetPinHash(hasher.Hash(request.TemporaryPin), mustChange: true, clock.UtcNow.UtcDateTime);
            audit?.Add("identity", "pin.reset", user.DisplayName, null, nameof(User), user.Id);
        }

        audit?.Add("identity", "user.access", user.DisplayName, new { role = role.Code, branches = request.BranchIds }, nameof(User), user.Id);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return CommandResult.Ok(userId);
    }

    /// <summary>Admin gives a temporary PIN (also unlocks); the user must choose a new one at next login.</summary>
    public async Task<CommandResult> ResetPinAsync(Guid userId, string temporaryPin, CancellationToken ct = default)
    {
        var pin = PinPolicy.Validate(temporaryPin);
        if (!pin.IsSuccess)
        {
            return CommandResult.Fail(pin.Error!.Code, pin.Error.Message);
        }

        var user = await db.Set<User>().FirstOrDefaultAsync(u => u.Id == userId, ct).ConfigureAwait(false);
        if (user is null)
        {
            return CommandResult.Fail("user.not_found", "User not found.");
        }

        user.SetPinHash(hasher.Hash(temporaryPin), mustChange: true, clock.UtcNow.UtcDateTime);
        audit?.Add("identity", "pin.reset", user.DisplayName, null, nameof(User), user.Id);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return CommandResult.Ok(userId);
    }

    public async Task<CommandResult> UnlockAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await db.Set<User>().FirstOrDefaultAsync(u => u.Id == userId, ct).ConfigureAwait(false);
        if (user is null)
        {
            return CommandResult.Fail("user.not_found", "User not found.");
        }

        user.Unlock();
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return CommandResult.Ok(userId);
    }

    /// <summary>The logged-in user's app language ("en" / "pt").</summary>
    public async Task<CommandResult> SetOwnLanguageAsync(Guid userId, string? language, CancellationToken ct = default)
    {
        var user = await db.Set<User>().FirstOrDefaultAsync(u => u.Id == userId, ct).ConfigureAwait(false);
        if (user is null)
        {
            return CommandResult.Fail("user.not_found", "User not found.");
        }

        user.Language = NormalizeLanguage(language);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return CommandResult.Ok(userId);
    }

    /// <summary>The logged-in user sets their own new PIN (after a temporary PIN).</summary>
    public async Task<CommandResult> ChangeOwnPinAsync(Guid userId, string newPin, CancellationToken ct = default)
    {
        var pin = PinPolicy.Validate(newPin);
        if (!pin.IsSuccess)
        {
            return CommandResult.Fail(pin.Error!.Code, pin.Error.Message);
        }

        var user = await db.Set<User>().FirstOrDefaultAsync(u => u.Id == userId, ct).ConfigureAwait(false);
        if (user is null)
        {
            return CommandResult.Fail("user.not_found", "User not found.");
        }

        user.SetPinHash(hasher.Hash(newPin), mustChange: false, clock.UtcNow.UtcDateTime);
        audit?.Add("identity", "pin.changed", user.DisplayName, null, nameof(User), user.Id);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return CommandResult.Ok(userId);
    }

    /// <summary>
    /// "Forgot PIN?" on an admin tile: the recovery key sets a new PIN. The used key is retired and
    /// a new one issued (shown once). Wrong keys count as failed logins (lockout applies).
    /// </summary>
    public async Task<RecoverAdminResult> RecoverAdminAsync(RecoverAdminRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.UtcNow.UtcDateTime;
        var user = await db.Set<User>().FirstOrDefaultAsync(u => u.Id == request.UserId, ct).ConfigureAwait(false);
        if (user is null || !await IsAdminAsync(user.Id, ct).ConfigureAwait(false))
        {
            return new RecoverAdminResult(false, null, "recover.not_admin");
        }

        if (user.IsLocked(now))
        {
            return new RecoverAdminResult(false, null, "user.locked");
        }

        var pin = PinPolicy.Validate(request.NewPin);
        if (!pin.IsSuccess)
        {
            return new RecoverAdminResult(false, null, pin.Error!.Code);
        }

        var typed = RecoveryKeyGenerator.Normalize(request.RecoveryKey ?? string.Empty);
        var keys = await db.Set<RecoveryKey>().Where(k => k.UsedAtUtc == null).ToListAsync(ct).ConfigureAwait(false);
        var match = keys.FirstOrDefault(k => hasher.Verify(k.KeyHash, typed));
        if (match is null)
        {
            user.RegisterFailedAttempt(now);
            audit?.Add("identity", "recover.failed", user.DisplayName, null, nameof(User), user.Id, user.Id);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return new RecoverAdminResult(false, null, "recover.wrong_key");
        }

        match.MarkUsed(now);
        user.SetPinHash(hasher.Hash(request.NewPin), mustChange: false, now);
        var newKey = RecoveryKeyGenerator.Create();
        db.Add(new RecoveryKey(hasher.Hash(RecoveryKeyGenerator.Normalize(newKey))) { CompanyId = user.CompanyId });
        audit?.Add("identity", "admin.recovered", user.DisplayName, null, nameof(User), user.Id, user.Id);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        if (notifier is not null)
        {
            // Every admin learns that the recovery key was used (and a new one issued).
            await notifier.NotifyPermissionAsync("users.manage",
                new NotificationMessage("admin.recovered", "Notify_admin_recovered", user.DisplayName, "users"), ct).ConfigureAwait(false);
        }

        return new RecoverAdminResult(true, newKey, null);
    }

    private static CommandResult? Validate(SaveUserRequest request, bool isNew)
    {
        if (string.IsNullOrWhiteSpace(request.DisplayName))
        {
            return CommandResult.Fail("user.name", "Enter the user's name.");
        }

        if (request.BranchIds is null || request.BranchIds.Count == 0)
        {
            return CommandResult.Fail("user.branches", "Give the user access to at least one branch.");
        }

        if (isNew || !string.IsNullOrEmpty(request.TemporaryPin))
        {
            var pin = PinPolicy.Validate(request.TemporaryPin);
            if (!pin.IsSuccess)
            {
                return CommandResult.Fail(pin.Error!.Code, pin.Error.Message);
            }
        }

        return null;
    }

    private void AddBranches(Guid userId, IReadOnlyList<Guid> branchIds)
    {
        var first = true;
        foreach (var branchId in branchIds.Distinct())
        {
            db.Add(new UserBranch { UserId = userId, BranchId = branchId, IsDefault = first });
            first = false;
        }
    }

    private Task<Role?> FindRoleAsync(string code, CancellationToken ct) =>
        db.Set<Role>().FirstOrDefaultAsync(r => r.Code == code, ct);

    private Task<bool> IsAdminAsync(Guid userId, CancellationToken ct) =>
        db.Set<UserRole>().Where(ur => ur.UserId == userId)
            .Join(db.Set<Role>(), ur => ur.RoleId, r => r.Id, (ur, r) => r.Code)
            .AnyAsync(code => code == SystemRoles.Admin, ct);

    private Task<int> ActiveAdminCountAsync(CancellationToken ct) =>
        db.Set<User>().Where(u => u.IsActive)
            .Join(db.Set<UserRole>(), u => u.Id, ur => ur.UserId, (u, ur) => ur.RoleId)
            .Join(db.Set<Role>(), roleId => roleId, r => r.Id, (roleId, r) => r.Code)
            .CountAsync(code => code == SystemRoles.Admin, ct);

    private static string NormalizeLanguage(string? language) => language is "pt" ? "pt" : "en";
}
