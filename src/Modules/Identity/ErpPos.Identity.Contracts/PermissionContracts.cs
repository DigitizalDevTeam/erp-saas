namespace ErpPos.Identity.Contracts;

/// <summary>How a role may use a permission (LOGIN-POS-SECURITY §3.5).</summary>
public enum PermissionMode
{
    /// <summary>Not allowed.</summary>
    None = 0,

    /// <summary>Allowed, but a manager must approve each time (name + PIN).</summary>
    WithApproval = 1,

    /// <summary>Allowed without approval; users with this mode can also approve others.</summary>
    Direct = 2,
}

/// <summary>A permission in the catalogue. Modules register their own; sensitive ones can require approval.</summary>
/// <param name="Code">Stable code, e.g. "pos.line.void".</param>
/// <param name="Module">Group shown in the roles screen, e.g. "pos".</param>
/// <param name="IsSensitive">Sensitive actions offer the "with approval" level.</param>
public sealed record PermissionDefinition(string Code, string Module, bool IsSensitive);

public static class PermissionRoutes
{
    public const string Catalogue = "/api/v1/permissions";
    public const string RolePermissions = "/api/v1/roles/{0}/permissions";
    public const string Approvals = "/api/v1/approvals";
    public const string Approvers = "/api/v1/approvals/approvers";
}

public sealed record RolePermissionLevel(string Code, PermissionMode Mode);

public sealed record SaveRolePermissionsRequest(IReadOnlyList<RolePermissionLevel> Permissions);

/// <summary>Who may approve an action: users with the "direct" level for it.</summary>
public sealed record ApproverTile(Guid UserId, string DisplayName, string Initials, string RoleCode, string RoleName);

/// <param name="ActionCode">The permission being approved, e.g. "pos.line.void".</param>
/// <param name="TargetType">What it applies to, e.g. "pos_line".</param>
/// <param name="TargetId">The record, when known.</param>
public sealed record ApprovalRequest(
    string ActionCode,
    string? TargetType,
    Guid? TargetId,
    string? Reason,
    Guid ApproverUserId,
    string ApproverPin);

/// <summary>On success, <see cref="ApprovalId"/> is passed with the action (valid once, 5 minutes).</summary>
public sealed record ApprovalResult(bool Success, Guid? ApprovalId, string? ErrorCode);
