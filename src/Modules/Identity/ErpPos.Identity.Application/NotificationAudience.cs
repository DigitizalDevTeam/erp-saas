using ErpPos.Identity.Domain;
using ErpPos.Platform.Data;
using ErpPos.Platform.Data.Platform;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Identity.Application;

/// <summary>Who gets a notification sent to a permission: active users holding it at any level, and every admin.</summary>
public sealed class NotificationAudience(ErpPosDbContext db) : INotificationAudience
{
    public async Task<IReadOnlyList<Guid>> UsersWithPermissionAsync(string permission, CancellationToken cancellationToken = default)
    {
        var roleIds = await db.Set<Role>().Where(r => r.Code == SystemRoles.Admin).Select(r => r.Id)
            .Union(db.Set<RolePermissionGrant>().Where(g => g.PermissionCode == permission && g.Mode > 0).Select(g => g.RoleId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return await db.Set<UserRole>().Where(ur => roleIds.Contains(ur.RoleId))
            .Join(db.Set<User>().Where(u => u.IsActive && !u.IsDeleted), ur => ur.UserId, u => u.Id, (ur, u) => u.Id)
            .Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
    }
}
