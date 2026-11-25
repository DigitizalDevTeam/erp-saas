using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ErpPos.Platform.Data;

/// <summary>
/// Fills the audit columns and bumps <see cref="Entity.Version"/> on every save, so business code
/// never sets them and a stale edit is refused (optimistic locking, PLAN §3.1).
/// </summary>
public sealed class AuditInterceptor(IClock clock, ICurrentActor actor) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Stamp(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Stamp(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void Stamp(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var now = clock.UtcNow.UtcDateTime;
        foreach (var entry in context.ChangeTracker.Entries<Entity>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAtUtc = now;
                    entry.Entity.CreatedBy = actor.UserId;
                    entry.Entity.DeviceId = actor.DeviceId;
                    entry.Entity.Version = 1;
                    break;
                case EntityState.Modified:
                    entry.Entity.UpdatedAtUtc = now;
                    entry.Entity.UpdatedBy = actor.UserId;
                    entry.Entity.DeviceId = actor.DeviceId;
                    entry.Entity.Version++;
                    break;
                case EntityState.Deleted:
                    // Records are soft-deleted; hard deletes are not allowed for entities.
                    entry.State = EntityState.Modified;
                    entry.Entity.IsDeleted = true;
                    entry.Entity.UpdatedAtUtc = now;
                    entry.Entity.UpdatedBy = actor.UserId;
                    entry.Entity.Version++;
                    break;
                default:
                    break;
            }
        }
    }
}
