namespace ErpPos.Identity.Contracts;

/// <summary>Identity API routes (shared by Hub and desktop).</summary>
public static class IdentityRoutes
{
    public const string LoginUsers = "/api/v1/auth/users";
    public const string Login = "/api/v1/auth/login";
    public const string PasswordLogin = "/api/v1/auth/login/password";
    public const string SetupStatus = "/api/v1/setup/status";
    public const string Setup = "/api/v1/setup";
}

/// <summary>A user tile on the login screen.</summary>
public sealed record LoginTile(Guid UserId, string DisplayName, string Initials, string RoleName, bool IsLocked, string RoleCode = "");

public sealed record LoginRequest(Guid UserId, string Pin);

/// <summary>Sign in with the ERP SaaS e-mail and password (checked on the Server PC, works offline).</summary>
public sealed record PasswordLoginRequest(string Email, string Password);

/// <param name="ErrorCode">pin.wrong, user.locked, user.inactive …; null on success.</param>
public sealed record LoginResult(
    bool Success,
    string? Token,
    DateTimeOffset? ExpiresAtUtc,
    Guid? UserId,
    string? DisplayName,
    string? Language,
    bool MustChangePin,
    string? ErrorCode,
    DateTimeOffset? LockedUntilUtc,
    IReadOnlyList<string>? Roles = null,
    IReadOnlyDictionary<string, PermissionMode>? Permissions = null)
{
    public static LoginResult Failed(string code, DateTimeOffset? lockedUntil = null) =>
        new(false, null, null, null, null, null, false, code, lockedUntil);
}

public sealed record SetupStatus(bool IsSetUp);

/// <summary>First-run setup on the server PC (PLAN §2.3 step 4).</summary>
public sealed record SetupRequest(
    string CompanyName,
    string? TaxNumber,
    string BaseCurrency,
    string DocumentLanguage,
    string BranchName,
    string AdminName,
    string AdminPin);

/// <summary>The recovery key is returned once and never shown again.</summary>
public sealed record SetupResult(bool Success, string? RecoveryKey, string? ErrorCode, string? ErrorMessage);
