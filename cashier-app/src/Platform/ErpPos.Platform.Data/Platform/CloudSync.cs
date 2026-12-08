using System.Globalization;
using System.Text.Json;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Platform.Data.Platform;

/// <summary>
/// Which local record a row from ERP SaaS became (POS-LAN-PLAN §6): ERP SaaS ids are integers per
/// table, local ids are GUIDs. One row per (entity, cloud id).
/// </summary>
public sealed class CloudMapEntry : Entity, INotAudited
{
    private CloudMapEntry()
    {
    }

    public CloudMapEntry(string entity, long cloudId, Guid localId)
    {
        Entity = entity;
        CloudId = cloudId;
        LocalId = localId;
    }

    /// <summary>The sync entity name, e.g. "products", "pos_tables".</summary>
    public string Entity { get; private set; } = string.Empty;

    public long CloudId { get; private set; }

    public Guid LocalId { get; set; }
}

/// <summary>Where the pull of one entity stands: the /changes cursor, last snapshot, last error.</summary>
public sealed class CloudCursor : Entity, INotAudited
{
    private CloudCursor()
    {
    }

    public CloudCursor(string entity) => Entity = entity;

    public string Entity { get; private set; } = string.Empty;

    /// <summary>ERP SaaS "updated_at|id" keyset cursor; null until the first snapshot is complete.</summary>
    public string? Cursor { get; set; }

    public DateTime? BootstrappedAtUtc { get; set; }

    public DateTime? LastPullAtUtc { get; set; }

    public int Rows { get; set; }

    public string? LastError { get; set; }
}

public enum SyncOutboxStatus
{
    /// <summary>Waiting to be sent (or to be retried).</summary>
    Pending = 0,

    /// <summary>ERP SaaS applied it (or already had it).</summary>
    Acked = 1,

    /// <summary>Refused by ERP SaaS or can't be built: kept, shown, retried after a fix — never dropped.</summary>
    Quarantined = 2,
}

/// <summary>
/// A business change to send to ERP SaaS (POS-LAN-PLAN §6.1), written in the <b>same transaction</b> as the change
/// itself, so a sale can never exist without its outbox row. The payload is built when sending, from the records
/// (with ERP SaaS ids from <see cref="CloudMapEntry"/>). Its id is the event id ERP SaaS uses to drop repeats.
/// </summary>
public sealed class SyncOutboxEntry : Entity, INotAudited
{
    private SyncOutboxEntry()
    {
    }

    public SyncOutboxEntry(string type, Guid aggregateId, DateTime createdAtUtc)
    {
        Type = type;
        AggregateId = aggregateId;
        Seq = createdAtUtc.Ticks;
    }

    /// <summary>e.g. "sale.completed", "sale.voided", "sale.returned".</summary>
    public string Type { get; private set; } = string.Empty;

    /// <summary>The record the event is about (the sale's id).</summary>
    public Guid AggregateId { get; private set; }

    /// <summary>Send order (creation time in ticks).</summary>
    public long Seq { get; private set; }

    public SyncOutboxStatus Status { get; set; }

    public int Attempts { get; set; }

    public DateTime? NextAttemptAtUtc { get; set; }

    public string? LastError { get; set; }

    /// <summary>ERP SaaS id of what it became (e.g. pos.id).</summary>
    public long? CloudRef { get; set; }

    public DateTime? AckedAtUtc { get; set; }
}

/// <summary>A module's outgoing events: builds the ERP SaaS payload of an outbox row from its own records.</summary>
public interface ICloudEventSource
{
    /// <summary>Event types this source builds and ERP SaaS can apply now (others wait in the outbox).</summary>
    IReadOnlyCollection<string> Types { get; }

    /// <summary>The payload; throws <see cref="CloudEventException"/> when it can't be sent as is (quarantined with the reason).</summary>
    Task<object> BuildAsync(SyncOutboxEntry entry, CloudImportContext context, CancellationToken ct);
}

/// <summary>An event that can't be sent as it is (e.g. a product that isn't in ERP SaaS).</summary>
public sealed class CloudEventException(string message) : Exception(message);

/// <summary>
/// A module's import of one ERP SaaS entity into its own tables (each module writes only its own
/// tables; the Hub only fetches and hands the rows over).
/// </summary>
public interface ICloudImporter
{
    /// <summary>Sync entity name as ERP SaaS serves it (api/pos-sync/v1 ?entity=).</summary>
    string Entity { get; }

    /// <summary>Import order: entities others point to come first (branches before warehouses…).</summary>
    int Order { get; }

    /// <summary>Upserts the rows (new or changed); a row with deleted_at set is a tombstone.</summary>
    Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct);

    /// <summary>Rows no longer in ERP SaaS (hard-deleted there): soft-delete them here.</summary>
    Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct);
}

/// <summary>What an importer needs: the id map, the company, and JSON helpers.</summary>
public sealed class CloudImportContext(ErpPosDbContext db, Guid companyId, Dictionary<string, object>? items = null)
{
    private readonly Dictionary<(string, long), Guid> _cache = [];

    public ErpPosDbContext Db => db;

    /// <summary>Hand-over between importers of one pull (e.g. an area's floor layout for its tables).</summary>
    public Dictionary<string, object> Items { get; } = items ?? new(StringComparer.Ordinal);

    /// <summary>The local company the synced data belongs to.</summary>
    public Guid CompanyId => companyId;

    /// <summary>The ERP SaaS id of a local record (null when it didn't come from ERP SaaS, e.g. made at the till).</summary>
    public async Task<long?> CloudIdAsync(string entity, Guid? localId, CancellationToken ct)
    {
        if (localId is not { } id || id == Guid.Empty)
        {
            return null;
        }

        var cloud = await db.Set<CloudMapEntry>().AsNoTracking().Where(m => m.Entity == entity && m.LocalId == id)
            .OrderBy(m => m.CloudId).Select(m => (long?)m.CloudId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return cloud;
    }

    public async Task<Guid?> LocalIdAsync(string entity, long? cloudId, CancellationToken ct)
    {
        if (cloudId is not { } id || id <= 0)
        {
            return null;
        }

        if (_cache.TryGetValue((entity, id), out var cached))
        {
            return cached;
        }

        var local = await db.Set<CloudMapEntry>().AsNoTracking().Where(m => m.Entity == entity && m.CloudId == id)
            .Select(m => (Guid?)m.LocalId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (local is { } found)
        {
            _cache[(entity, id)] = found;
        }

        return local;
    }

    /// <summary>
    /// A record made here before pairing (first-run setup's branch, warehouse…) that no cloud record has taken yet:
    /// the first cloud record takes it over, so tills and settings pointing at it keep working. Same name first.
    /// </summary>
    public async Task<T?> UnclaimedAsync<T>(string entity, IQueryable<T> candidates, Func<T, string> name, string wantedName, CancellationToken ct)
        where T : SharedKernel.Entity
    {
        ArgumentNullException.ThrowIfNull(name);
        var claimed = (await db.Set<CloudMapEntry>().Where(m => m.Entity == entity).Select(m => m.LocalId).ToListAsync(ct).ConfigureAwait(false))
            .Concat(db.ChangeTracker.Entries<CloudMapEntry>().Where(e => e.Entity.Entity == entity).Select(e => e.Entity.LocalId))
            .ToHashSet();
        var free = (await candidates.OrderBy(x => x.CreatedAtUtc).ToListAsync(ct).ConfigureAwait(false)).Where(x => !claimed.Contains(x.Id)).ToList();
        return free.FirstOrDefault(x => string.Equals(name(x), wantedName, StringComparison.OrdinalIgnoreCase)) ?? free.FirstOrDefault();
    }

    /// <summary>Records that <paramref name="cloudId"/> is <paramref name="localId"/> here (added to the pending save).</summary>
    public async Task MapAsync(string entity, long cloudId, Guid localId, CancellationToken ct)
    {
        var existing = await db.Set<CloudMapEntry>().FirstOrDefaultAsync(m => m.Entity == entity && m.CloudId == cloudId, ct).ConfigureAwait(false)
            ?? db.ChangeTracker.Entries<CloudMapEntry>().Select(e => e.Entity).FirstOrDefault(m => m.Entity == entity && m.CloudId == cloudId);
        if (existing is null)
        {
            db.Add(new CloudMapEntry(entity, cloudId, localId) { CompanyId = companyId });
        }
        else
        {
            existing.LocalId = localId;
        }

        _cache[(entity, cloudId)] = localId;
    }

    // ---- JSON helpers (ERP SaaS sends numbers as numbers or strings, booleans as 0/1) ------------

    public static long? Number(JsonElement row, string name) =>
        row.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetInt64(out var l) ? l : (long)v.GetDouble(),
            JsonValueKind.String => long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : null,
            _ => null,
        } : null;

    public static decimal Amount(JsonElement row, string name, decimal fallback = 0) =>
        row.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDecimal(),
            JsonValueKind.String => decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : fallback,
            _ => fallback,
        } : fallback;

    public static string? Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(v.GetString()) ? null : v.GetString()!.Trim(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        } : null;

    public static bool Flag(JsonElement row, string name, bool fallback = false) =>
        row.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => v.GetDouble() != 0,
            JsonValueKind.String => v.GetString() is "1" or "true" or "yes" or "on",
            _ => fallback,
        } : fallback;

    /// <summary>A soft-deleted row (product deleted_at set) or an inactive/removed flag.</summary>
    public static bool IsTombstone(JsonElement row) =>
        row.TryGetProperty("deleted_at", out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(v.GetString());

    public static IReadOnlyList<string> Texts(JsonElement row, string name) =>
        row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : [];
}

/// <summary>
/// ERP SaaS stock (api/pos-sync/v1/stock) → local balances: local = cloud quantity + local movements
/// ERP SaaS doesn't know yet (made here since <paramref name="sinceUtc"/>, not yet uploaded).
/// </summary>
public interface ICloudStockImporter
{
    /// <param name="sinceUtc">Local movements from here on are not in ERP SaaS yet (they are added to its figure)…</param>
    /// <param name="syncedSources">…except those of these sources (sales ERP SaaS already applied: sale and line ids).</param>
    Task<int> ApplyAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, DateTime sinceUtc, IReadOnlySet<Guid> syncedSources, CancellationToken ct);
}

/// <summary>
/// Which local stock movements ERP SaaS doesn't know yet: from the oldest sale not applied there (waiting or
/// quarantined) or open restaurant order, minus the sales it already applied after that.
/// </summary>
public interface ICloudStockWindow
{
    Task<(DateTime SinceUtc, IReadOnlySet<Guid> SyncedSources)> GetAsync(CloudImportContext context, DateTime pairedAtUtc, CancellationToken ct);
}

public static class CloudEvents
{
    /// <summary>
    /// Queues a change for ERP SaaS in the pending save (call inside the change's transaction).
    /// Contexts without the platform tables (one module's unit tests) skip it, like the audit trail.
    /// </summary>
    public static void QueueCloudEvent(this ErpPosDbContext db, string type, Guid aggregateId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (db.Model.FindEntityType(typeof(SyncOutboxEntry)) is not null)
        {
            db.Add(new SyncOutboxEntry(type, aggregateId, nowUtc));
        }
    }
}
