using ErpPos.Identity.Contracts;
using ErpPos.Identity.Domain;
using ErpPos.Platform.Data;
using ErpPos.Platform.Data.Platform;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Identity.Application;

/// <summary>
/// Permission catalogue, role levels (none / with approval / direct) and manager approvals
/// (LOGIN-POS-SECURITY §3.4–3.5). Replaces erp-saas's hard-coded role checks.
/// </summary>
public sealed class PermissionService(ErpPosDbContext db, SecretHasher hasher, IClock clock, IAuditLog? audit = null)
{
    public static IReadOnlyList<PermissionDefinition> Catalogue { get; } =
        PermissionCatalogue.All.Select(p => new PermissionDefinition(p.Code, p.Module, p.Sensitive)).ToList();

    /// <summary>Adds default grants for any role/permission pair that has none yet (new roles, new modules).</summary>
    public async Task EnsureDefaultsAsync(CancellationToken ct = default)
    {
        var roles = await db.Set<Role>().ToListAsync(ct).ConfigureAwait(false);
        var existing = await db.Set<RolePermissionGrant>().Select(g => new { g.RoleId, g.PermissionCode })
            .ToListAsync(ct).ConfigureAwait(false);
        var known = existing.Select(e => (e.RoleId, e.PermissionCode)).ToHashSet();

        foreach (var role in roles)
        {
            foreach (var p in PermissionCatalogue.All.Where(p => !known.Contains((role.Id, p.Code))))
            {
                db.Add(new RolePermissionGrant { RoleId = role.Id, PermissionCode = p.Code, Mode = PermissionCatalogue.DefaultFor(role.Code, p.Code) });
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The user's level per permission (highest over their roles). Admins have everything.</summary>
    public async Task<Dictionary<string, PermissionMode>> GetUserPermissionsAsync(Guid userId, CancellationToken ct = default)
    {
        var roleIds = await db.Set<UserRole>().Where(ur => ur.UserId == userId).Select(ur => ur.RoleId).ToListAsync(ct).ConfigureAwait(false);
        var isAdmin = await db.Set<Role>().AnyAsync(r => roleIds.Contains(r.Id) && r.Code == SystemRoles.Admin, ct).ConfigureAwait(false);
        if (isAdmin)
        {
            return Catalogue.ToDictionary(p => p.Code, _ => PermissionMode.Direct);
        }

        var grants = await db.Set<RolePermissionGrant>().Where(g => roleIds.Contains(g.RoleId)).ToListAsync(ct).ConfigureAwait(false);
        return grants.GroupBy(g => g.PermissionCode)
            .ToDictionary(g => g.Key, g => (PermissionMode)g.Max(x => x.Mode));
    }

    public async Task<PermissionMode> GetModeAsync(Guid userId, string permissionCode, CancellationToken ct = default) =>
        (await GetUserPermissionsAsync(userId, ct).ConfigureAwait(false)).GetValueOrDefault(permissionCode, PermissionMode.None);

    public async Task<IReadOnlyList<RolePermissionLevel>> GetRolePermissionsAsync(Guid roleId, CancellationToken ct = default)
    {
        var grants = await db.Set<RolePermissionGrant>().Where(g => g.RoleId == roleId).ToListAsync(ct).ConfigureAwait(false);
        return Catalogue
            .Select(p => new RolePermissionLevel(p.Code, (PermissionMode)(grants.FirstOrDefault(g => g.PermissionCode == p.Code)?.Mode ?? 0)))
            .ToList();
    }

    /// <summary>Saves a role's levels. The Admin role always keeps every permission and can't be edited.</summary>
    public async Task<CommandResult> SaveRolePermissionsAsync(Guid roleId, IReadOnlyList<RolePermissionLevel> permissions, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        var role = await db.Set<Role>().FirstOrDefaultAsync(r => r.Id == roleId, ct).ConfigureAwait(false);
        if (role is null)
        {
            return CommandResult.Fail("role.not_found", "Role not found.");
        }

        if (role.Code == SystemRoles.Admin)
        {
            return CommandResult.Fail("role.admin_fixed", "The Administrator role always has every permission.");
        }

        var grants = await db.Set<RolePermissionGrant>().Where(g => g.RoleId == roleId).ToListAsync(ct).ConfigureAwait(false);
        var changes = new Dictionary<string, object>();
        foreach (var p in permissions.Where(p => Catalogue.Any(c => c.Code == p.Code)))
        {
            var definition = Catalogue.First(c => c.Code == p.Code);
            var mode = p.Mode == PermissionMode.WithApproval && !definition.IsSensitive ? PermissionMode.Direct : p.Mode;
            var grant = grants.FirstOrDefault(g => g.PermissionCode == p.Code);
            var before = (PermissionMode)(grant?.Mode ?? 0);
            if (grant is null)
            {
                db.Add(new RolePermissionGrant { RoleId = roleId, PermissionCode = p.Code, Mode = (int)mode });
            }
            else
            {
                grant.Mode = (int)mode;
            }

            if (before != mode)
            {
                changes[p.Code] = new { from = before.ToString(), to = mode.ToString() };
            }
        }

        // Grants are a link table (no entity), so the change is logged here.
        if (changes.Count > 0)
        {
            audit?.Add("identity", "role.permissions", $"{role.Name} ({string.Join(", ", changes.Keys)})", changes, nameof(Role), role.Id);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return CommandResult.Ok(roleId);
    }

    /// <summary>Active users who may approve this action (direct level), for the approval dialog.</summary>
    public async Task<IReadOnlyList<ApproverTile>> ListApproversAsync(string actionCode, CancellationToken ct = default)
    {
        var users = await db.Set<User>().Where(u => u.IsActive).OrderBy(u => u.DisplayName).ToListAsync(ct).ConfigureAwait(false);
        var result = new List<ApproverTile>();
        foreach (var user in users)
        {
            if (await GetModeAsync(user.Id, actionCode, ct).ConfigureAwait(false) == PermissionMode.Direct)
            {
                var role = await db.Set<UserRole>().Where(ur => ur.UserId == user.Id)
                    .Join(db.Set<Role>(), ur => ur.RoleId, r => r.Id, (ur, r) => new { r.Code, r.Name })
                    .FirstOrDefaultAsync(ct).ConfigureAwait(false);
                result.Add(new ApproverTile(user.Id, user.DisplayName, user.Initials, role?.Code ?? string.Empty, role?.Name ?? string.Empty));
            }
        }

        return result;
    }

    /// <summary>
    /// A manager approves an action with their own PIN. Wrong PINs count towards the approver's
    /// lockout, like a login. The approver is recorded with the reason.
    /// </summary>
    public async Task<ApprovalResult> ApproveAsync(ApprovalRequest request, Guid? requestedBy, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.UtcNow.UtcDateTime;
        var approver = await db.Set<User>().FirstOrDefaultAsync(u => u.Id == request.ApproverUserId && u.IsActive, ct).ConfigureAwait(false);
        if (approver is null || await GetModeAsync(approver.Id, request.ActionCode, ct).ConfigureAwait(false) != PermissionMode.Direct)
        {
            return new ApprovalResult(false, null, "approval.not_allowed");
        }

        if (approver.IsLocked(now))
        {
            return new ApprovalResult(false, null, "user.locked");
        }

        if (!hasher.Verify(approver.PinHash, request.ApproverPin ?? string.Empty))
        {
            approver.RegisterFailedAttempt(now);
            audit?.Add("identity", "approval.failed", $"{request.ActionCode}: {approver.DisplayName}",
                new { request.ActionCode, request.TargetType, request.TargetId, approver = approver.Id }, request.TargetType, request.TargetId);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return new ApprovalResult(false, null, approver.IsLocked(now) ? "user.locked" : "pin.wrong");
        }

        approver.Unlock();
        var approval = new Approval(request.ActionCode, request.TargetType, request.TargetId,
            string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim(), requestedBy, approver.Id, now)
        {
            CompanyId = approver.CompanyId,
        };
        db.Add(approval);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new ApprovalResult(true, approval.Id, null);
    }

    /// <summary>
    /// Checks a sensitive action: allowed directly, or allowed with a valid, unused approval for this action.
    /// Used by every module's sensitive endpoints.
    /// </summary>
    public async Task<bool> AuthorizeActionAsync(Guid userId, string actionCode, Guid? approvalId, CancellationToken ct = default)
    {
        var mode = await GetModeAsync(userId, actionCode, ct).ConfigureAwait(false);
        if (mode == PermissionMode.Direct)
        {
            return true;
        }

        if (mode != PermissionMode.WithApproval || approvalId is null)
        {
            return false;
        }

        var approval = await db.Set<Approval>().FirstOrDefaultAsync(a => a.Id == approvalId, ct).ConfigureAwait(false);
        if (approval is null || !approval.TryUse(actionCode, clock.UtcNow.UtcDateTime))
        {
            return false;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }
}
