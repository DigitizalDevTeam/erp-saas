using System.Reflection;
using System.Text.Json;
using ErpPos.Platform.Data.Platform;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ErpPos.Platform.Data;

/// <summary>
/// On every save: fills the audit columns and bumps <see cref="Entity.Version"/> (optimistic
/// locking, PLAN §3.1), and writes one <see cref="AuditEntry"/> per created / changed / deleted
/// record with the old and new values (AUDIT E3). The trail is saved in the same transaction as
/// the change, so it can't miss or invent anything, and every module is audited without code.
/// </summary>
public sealed class AuditInterceptor(IClock clock, ICurrentActor actor) : SaveChangesInterceptor
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Base columns every record has; they are not "changes" worth showing.</summary>
    private static readonly HashSet<string> BaseColumns =
    [
        nameof(Entity.Id), nameof(Entity.CompanyId), nameof(Entity.CreatedAtUtc), nameof(Entity.CreatedBy),
        nameof(Entity.UpdatedAtUtc), nameof(Entity.UpdatedBy), nameof(Entity.DeviceId), nameof(Entity.Version), nameof(Entity.IsDeleted),
    ];

    /// <summary>Properties used to name a record in the audit summary, first match wins.</summary>
    private static readonly string[] NameProperties = ["Name", "DisplayName", "Code", "PrinterName", "Slot", "DocumentType", "Label"];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Process(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Process(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void Process(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var now = clock.UtcNow.UtcDateTime;

        // The trail needs the platform tables; contexts without them (unit tests of one module) skip it.
        if (context.Model.FindEntityType(typeof(AuditEntry)) is not null)
        {
            foreach (var audit in context.ChangeTracker.Entries<Entity>().ToList().Select(e => Describe(e, now)).OfType<AuditEntry>())
            {
                context.Add(audit);
            }
        }

        Stamp(context, now);
    }

    private AuditEntry? Describe(EntityEntry<Entity> entry, DateTime now)
    {
        if (entry.Entity is INotAudited || entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            return null;
        }

        var type = entry.Entity.GetType();
        var audited = entry.Properties
            .Where(p => !BaseColumns.Contains(p.Metadata.Name) && !p.Metadata.IsShadowProperty() && !IsNotAudited(type, p.Metadata.Name))
            .ToList();

        string action;
        Dictionary<string, object?> details;
        if (entry.State == EntityState.Added)
        {
            action = "created";
            details = audited.Where(p => p.CurrentValue is not null).ToDictionary(p => p.Metadata.Name, p => Value(p.CurrentValue));
        }
        else
        {
            var deleted = entry.State == EntityState.Deleted
                || (entry.Property(nameof(Entity.IsDeleted)).IsModified && entry.Entity.IsDeleted && !(bool)entry.Property(nameof(Entity.IsDeleted)).OriginalValue!);
            var changed = audited.Where(p => p.IsModified && !Equals(p.OriginalValue, p.CurrentValue)).ToList();
            if (!deleted && changed.Count == 0)
            {
                return null; // only stamps or not-audited fields changed (e.g. last seen)
            }

            action = deleted ? "deleted" : "updated";
            details = changed.ToDictionary(p => p.Metadata.Name, p => (object?)new { from = Value(p.OriginalValue), to = Value(p.CurrentValue) });
        }

        var name = NameProperties.Select(n => type.GetProperty(n)?.GetValue(entry.Entity) as string).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        var fields = action == "updated" ? " (" + string.Join(", ", details.Keys) + ")" : string.Empty;
        var summary = AuditLog.Truncate($"{name ?? type.Name}{fields}", 500);
        return new AuditEntry(now, actor.UserId, actor.DeviceId, ModuleOf(type), action, type.Name, entry.Entity.Id, summary,
            details.Count == 0 ? null : JsonSerializer.Serialize(details, Json));
    }

    private static bool IsNotAudited(Type type, string property) =>
        type.GetProperty(property, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetCustomAttribute<NotAuditedAttribute>() is not null;

    /// <summary>"ErpPos.Settings.Domain" → "settings".</summary>
    private static string ModuleOf(Type type)
    {
        var parts = (type.Namespace ?? string.Empty).Split('.');
        return parts.Length > 1 ? parts[1].ToLowerInvariant() : "platform";
    }

    private static object? Value(object? value) => value switch
    {
        null => null,
        byte[] => "(binary)",
        string s when s.Length > 200 => s[..199] + "…",
        Enum e => e.ToString(),
        _ => value,
    };

    private void Stamp(DbContext context, DateTime now)
    {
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
