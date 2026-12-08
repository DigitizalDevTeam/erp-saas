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
    Task<int> ApplyAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, DateTime sinceUtc, CancellationToken ct);
}
