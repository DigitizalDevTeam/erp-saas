namespace ErpPos.Identity.Contracts;

public static class UserRoutes
{
    public const string Users = "/api/v1/users";
    public const string Roles = "/api/v1/roles";
    public const string ChangeOwnPin = "/api/v1/auth/change-pin";

    /// <summary>PUT: the logged-in user's app language ("en" / "pt").</summary>
    public const string OwnLanguage = "/api/v1/auth/language";
    public const string RecoverAdmin = "/api/v1/auth/recover";
}

public sealed record RoleSummary(Guid Id, string Code, string Name);

public sealed record UserSummary(
    Guid Id,
    string DisplayName,
    string Initials,
    string RoleCode,
    string RoleName,
    IReadOnlyList<Guid> BranchIds,
    bool IsActive,
    bool ShowOnLogin,
    bool IsLocked,
    bool MustChangePin,
    string Language,
    DateTimeOffset? LastLoginAtUtc);

/// <summary>Create or edit a user. On create, <see cref="TemporaryPin"/> is required; the user must change it at first login.</summary>
public sealed record SaveUserRequest(
    string DisplayName,
    string RoleCode,
    IReadOnlyList<Guid> BranchIds,
    bool IsActive,
    bool ShowOnLogin,
    string Language,
    string? TemporaryPin);

public sealed record ResetPinRequest(string TemporaryPin);

public sealed record ChangePinRequest(string NewPin);

public sealed record ChangeLanguageRequest(string Language);

public sealed record RecoverAdminRequest(Guid UserId, string RecoveryKey, string NewPin);

/// <param name="NewRecoveryKey">A fresh key replaces the used one; shown once.</param>
public sealed record RecoverAdminResult(bool Success, string? NewRecoveryKey, string? ErrorCode);

/// <summary>Result of user admin commands: ok, or a business error code (user.last_admin, pin.trivial…).</summary>
public sealed record CommandResult(bool Success, string? ErrorCode, string? ErrorMessage, Guid? Id = null)
{
    public static CommandResult Ok(Guid? id = null) => new(true, null, null, id);

    public static CommandResult Fail(string code, string message) => new(false, code, message);
}
