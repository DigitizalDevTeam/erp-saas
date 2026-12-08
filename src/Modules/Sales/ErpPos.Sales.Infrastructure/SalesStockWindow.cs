using ErpPos.Platform.Data.Platform;
using ErpPos.Sales.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Infrastructure;

/// <summary>
/// Local stock = ERP SaaS figure + what ERP SaaS doesn't know yet: movements from the oldest sale it hasn't applied
/// (waiting or quarantined) or the oldest open restaurant order (its items already left for the kitchen), minus the
/// sales it already applied after that point (retail: the sale id; restaurant: its line ids, the kitchen issue).
/// </summary>
internal sealed class SalesStockWindow : ICloudStockWindow
{
    public async Task<(DateTime SinceUtc, IReadOnlySet<Guid> SyncedSources)> GetAsync(CloudImportContext context, DateTime pairedAtUtc, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var db = context.Db;
        var now = DateTime.UtcNow;
        var notApplied = await db.Set<SyncOutboxEntry>().AsNoTracking()
            .Where(e => e.Type.StartsWith("sale.") && e.Status != SyncOutboxStatus.Acked)
            .MinAsync(e => (DateTime?)e.CreatedAtUtc, ct).ConfigureAwait(false);
        var openOrder = await db.Set<TableOrder>().AsNoTracking().Where(o => o.Status == TableOrderStatus.Open)
            .MinAsync(o => (DateTime?)o.OpenedAtUtc, ct).ConfigureAwait(false);

        var since = new[] { notApplied ?? now, openOrder ?? now, now }.Min();
        if (since < pairedAtUtc)
        {
            since = pairedAtUtc;
        }

        var applied = await db.Set<SyncOutboxEntry>().AsNoTracking()
            .Where(e => e.Type == "sale.completed" && e.Status == SyncOutboxStatus.Acked && e.CreatedAtUtc >= since)
            .Select(e => e.AggregateId).ToListAsync(ct).ConfigureAwait(false);
        var lineIds = applied.Count == 0 ? [] : await db.Set<PosSaleLine>().AsNoTracking()
            .Where(l => applied.Contains(l.SaleId)).Select(l => l.Id).ToListAsync(ct).ConfigureAwait(false);
        return (since, applied.Concat(lineIds).ToHashSet());
    }
}
