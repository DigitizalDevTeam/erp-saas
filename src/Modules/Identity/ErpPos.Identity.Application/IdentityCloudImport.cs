using System.Text.Json;
using ErpPos.Identity.Domain;
using ErpPos.Platform.Data.Platform;
using Microsoft.EntityFrameworkCore;
using static ErpPos.Platform.Data.Platform.CloudImportContext;

namespace ErpPos.Identity.Application;

/// <summary>
/// ERP SaaS users → local users. The PIN arrives only as its bcrypt hash (users.pos_pin_hash), so the
/// tills check PINs offline without the plain PIN ever leaving ERP SaaS. The user's ERP SaaS
/// permissions choose the local role (RESTAURANT-PARITY §12):
/// company owner → Admin; "manage pos" or "pos restaurant manager" → Manager; "pos restaurant full" →
/// Cashier; "pos restaurant waiter" → Waiter; "manage pos production" → Kitchen; other POS users → Cashier.
/// </summary>
internal sealed class UserCloudImporter(SecretHasher hasher) : ICloudImporter
{
    public string Entity => "users";

    public int Order => 15;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        var roles = await context.Db.Set<Role>().ToDictionaryAsync(r => r.Code, r => r.Id, ct).ConfigureAwait(false);
        var hubBranches = await context.Db.Set<CloudMapEntry>().Where(m => m.Entity == "branches").Select(m => m.LocalId).ToListAsync(ct).ConfigureAwait(false);

        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            var name = Text(row, "name") ?? Text(row, "email") ?? $"User {cloudId}";
            var pinHash = Text(row, "pos_pin_hash");
            var enabled = Flag(row, "is_active", true) && Flag(row, "is_enable_login", true) && (Number(row, "delete_status") ?? 1) == 1;
            var roleCode = RoleFor(Text(row, "type"), Texts(row, "permissions"));

            var user = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false) is { } id
                ? await context.Db.Set<User>().FirstOrDefaultAsync(u => u.Id == id, ct).ConfigureAwait(false)
                : null;
            if (user is null)
            {
                if (roleCode is null)
                {
                    continue; // not a POS user: nothing to bring to the tills
                }

                // No PIN in ERP SaaS yet: an unusable hash until one is set there.
                user = new User(name, pinHash ?? hasher.Hash(Guid.NewGuid().ToString("N")));
                context.Db.Add(user);
                await context.MapAsync(Entity, cloudId, user.Id, ct).ConfigureAwait(false);
            }
            else
            {
                user.Rename(name);
                if (pinHash is not null && user.PinHash != pinHash)
                {
                    user.SetPinHash(pinHash, mustChange: false, DateTime.UtcNow);
                }
            }

            user.Email = Text(row, "email")?.ToLowerInvariant();
            user.PasswordHash = Text(row, "password") is { } password && SecretHasher.IsBcrypt(password) ? password : null;
            user.Language = Text(row, "lang") is "pt" or "pt-BR" or "pt_PT" ? "pt" : "en";
            user.IsActive = enabled && roleCode is not null;
            user.ShowOnLogin = user.IsActive && pinHash is not null;
            user.IsDeleted = false;

            await SyncRoleAsync(context, user.Id, roleCode is null ? null : roles.GetValueOrDefault(roleCode), ct).ConfigureAwait(false);
            var branch = await context.LocalIdAsync("branches", Number(row, "pos_branch_id"), ct).ConfigureAwait(false);
            await SyncBranchesAsync(context, user.Id, branch is { } b ? [b] : hubBranches, branch, ct).ConfigureAwait(false);
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct)
    {
        foreach (var u in await context.Db.Set<User>().Where(u => localIds.Contains(u.Id)).ToListAsync(ct).ConfigureAwait(false))
        {
            (u.IsActive, u.ShowOnLogin) = (false, false);
        }
    }

    internal static string? RoleFor(string? type, IReadOnlyList<string> permissions)
    {
        bool Has(string p) => permissions.Contains(p, StringComparer.OrdinalIgnoreCase);
        if (string.Equals(type, "company", StringComparison.OrdinalIgnoreCase))
        {
            return SystemRoles.Admin;
        }

        if (Has("manage pos") || Has("pos restaurant manager"))
        {
            return SystemRoles.Manager;
        }

        if (Has("pos restaurant full"))
        {
            return SystemRoles.Cashier;
        }

        if (Has("pos restaurant waiter"))
        {
            return SystemRoles.Waiter;
        }

        if (Has("manage pos production"))
        {
            return SystemRoles.Kitchen;
        }

        return Has("show pos") || Has("create pos") ? SystemRoles.Cashier : null;
    }

    private static async Task SyncRoleAsync(CloudImportContext context, Guid userId, Guid? roleId, CancellationToken ct)
    {
        var current = await context.Db.Set<UserRole>().Where(r => r.UserId == userId).ToListAsync(ct).ConfigureAwait(false);
        context.Db.RemoveRange(current.Where(r => r.RoleId != roleId));
        if (roleId is { } id && current.All(r => r.RoleId != id))
        {
            context.Db.Add(new UserRole { UserId = userId, RoleId = id });
        }
    }

    private static async Task SyncBranchesAsync(CloudImportContext context, Guid userId, List<Guid> branches, Guid? preferred, CancellationToken ct)
    {
        var current = await context.Db.Set<UserBranch>().Where(b => b.UserId == userId).ToListAsync(ct).ConfigureAwait(false);
        context.Db.RemoveRange(current.Where(b => !branches.Contains(b.BranchId)));
        var defaultBranch = preferred ?? (branches.Count > 0 ? branches[0] : Guid.Empty);
        foreach (var branchId in branches)
        {
            var row = current.FirstOrDefault(b => b.BranchId == branchId);
            if (row is null)
            {
                context.Db.Add(new UserBranch { UserId = userId, BranchId = branchId, IsDefault = branchId == defaultBranch });
            }
            else
            {
                row.IsDefault = branchId == defaultBranch;
            }
        }
    }
}
