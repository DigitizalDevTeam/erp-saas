using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>
/// Stock counts (PRODUCTS-INVENTORY §3.5): snapshot the system quantities, count, review the
/// differences, post them as count movements in one go.
/// </summary>
public sealed class CountService(ErpPosDbContext db, StockService stock, IDocumentNumbering numbering, ICurrentActor actor, IClock clock)
{
    public const string Source = "stock_count";

    public Task<InventoryResult> StartAsync(StartCountRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        return InventoryTransaction.RunAsync(db, async () =>
        {
            var warehouse = await db.Set<Warehouse>().AsNoTracking().FirstOrDefaultAsync(w => w.Id == r.WarehouseId && w.IsActive && !w.IsDeleted, ct).ConfigureAwait(false);
            if (warehouse is null || warehouse.Kind == WarehouseKind.Transit)
            {
                return InventoryResult.Fail("document.warehouse", "Choose an active warehouse.");
            }

            if (await db.Set<StockCount>().AnyAsync(c => c.WarehouseId == r.WarehouseId && c.Status == CountStatus.Counting, ct).ConfigureAwait(false))
            {
                return InventoryResult.Fail("count.open", "This warehouse already has a count in progress. Post or cancel it first.");
            }

            var categories = r.CategoryId is { } root ? await SubtreeAsync(root, ct).ConfigureAwait(false) : null;
            var products = await db.Set<Product>().AsNoTracking()
                .Where(p => p.TrackStock && !p.IsDeleted && (p.IsActive || db.Set<StockBalance>().Any(b => b.ProductId == p.Id && b.WarehouseId == r.WarehouseId && b.QtyOnHand != 0)))
                .Where(p => categories == null || (p.CategoryId != null && categories.Contains(p.CategoryId.Value)))
                .ToListAsync(ct).ConfigureAwait(false);
            var ids = products.Select(p => p.Id).ToList();
            var balances = await db.Set<StockBalance>().AsNoTracking().Where(b => b.WarehouseId == r.WarehouseId && ids.Contains(b.ProductId)).ToListAsync(ct).ConfigureAwait(false);
            var variants = await db.Set<Variant>().AsNoTracking().Where(v => ids.Contains(v.ProductId) && v.IsActive && !v.IsDeleted).ToListAsync(ct).ConfigureAwait(false);

            var number = await numbering.NextAsync("stock_count", r.Date, null, ct).ConfigureAwait(false);
            var count = new StockCount(number, r.Date, r.WarehouseId) { CategoryId = r.CategoryId, Note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim() };
            db.Add(count);
            foreach (var p in products)
            {
                if (p.Tracking == StockTracking.Lot)
                {
                    // One line per lot with stock; new lots come in through a receipt, not a count.
                    foreach (var b in balances.Where(b => b.ProductId == p.Id && b.LotId != Guid.Empty && b.QtyOnHand != 0))
                    {
                        db.Add(new StockCountLine(count.Id, p.Id, b.LotId, b.QtyOnHand) { VariantId = b.VariantId });
                    }
                }
                else
                {
                    // One line per variant (active ones, plus any old variant that still has stock).
                    var variantIds = variants.Where(v => v.ProductId == p.Id).Select(v => v.Id)
                        .Concat(balances.Where(b => b.ProductId == p.Id && b.VariantId != Guid.Empty && b.QtyOnHand != 0).Select(b => b.VariantId))
                        .Distinct().ToList();
                    if (variantIds.Count == 0)
                    {
                        variantIds.Add(Guid.Empty);
                    }

                    foreach (var variantId in variantIds)
                    {
                        var qty = balances.Where(b => b.ProductId == p.Id && b.VariantId == variantId && b.LotId == Guid.Empty).Sum(b => b.QtyOnHand);
                        db.Add(new StockCountLine(count.Id, p.Id, Guid.Empty, qty) { VariantId = variantId });
                    }
                }
            }

            return InventoryResult.Ok(count.Id);
        }, ct);
    }

    public Task<InventoryResult> SaveAsync(Guid id, SaveCountRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        return InventoryTransaction.RunAsync(db, async () =>
        {
            var count = await db.Set<StockCount>().FirstOrDefaultAsync(c => c.Id == id, ct).ConfigureAwait(false);
            if (count is not { Status: CountStatus.Counting })
            {
                return InventoryResult.Fail("count.status", "This count is closed.");
            }

            var ids = r.Lines.Select(l => l.LineId).ToList();
            var lines = await db.Set<StockCountLine>().Where(l => l.CountId == id && ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct).ConfigureAwait(false);
            foreach (var entry in r.Lines)
            {
                if (entry.Qty is < 0)
                {
                    return InventoryResult.Fail("count.qty", "Counted quantities can't be negative.");
                }

                if (lines.TryGetValue(entry.LineId, out var line))
                {
                    line.CountedQty = entry.Qty;
                }
            }

            return InventoryResult.Ok(id);
        }, ct);
    }

    /// <summary>Posts counted − system for every counted line (uncounted lines change nothing).</summary>
    public Task<InventoryResult> PostAsync(Guid id, CancellationToken ct = default) => InventoryTransaction.RunAsync(db, async () =>
    {
        var count = await db.Set<StockCount>().FirstOrDefaultAsync(c => c.Id == id, ct).ConfigureAwait(false);
        if (count is not { Status: CountStatus.Counting })
        {
            return InventoryResult.Fail("count.status", "This count is closed.");
        }

        var lines = await db.Set<StockCountLine>().Where(l => l.CountId == id && l.CountedQty != null && l.CountedQty != l.SystemQty).ToListAsync(ct).ConfigureAwait(false);
        var productIds = lines.Select(l => l.ProductId).Distinct().ToList();
        var products = await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        var serialProduct = lines.FirstOrDefault(l => products[l.ProductId].Tracking == StockTracking.Serial);
        if (serialProduct is not null)
        {
            return InventoryResult.Fail("count.serial", $"{products[serialProduct.ProductId].Name}: serial-numbered items differ. Adjust them with the serial numbers (Adjust stock), then count again.");
        }

        var lotIds = lines.Where(l => l.LotId != Guid.Empty).Select(l => l.LotId).ToList();
        var lots = await db.Set<Lot>().AsNoTracking().Where(l => lotIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.LotNo, ct).ConfigureAwait(false);
        var postLines = lines.Select(l => new StockLine(count.WarehouseId, l.ProductId, l.CountedQty!.Value - l.SystemQty, null, l.Id,
            l.LotId == Guid.Empty ? null : lots.GetValueOrDefault(l.LotId), null, null, l.VariantId)).ToList();

        // A count corrects stock in both directions, and goes below zero only if the stock already moved below the count.
        var posted = await stock.PostAsync(new StockPosting(MovementType.CountAdjustment, Source, count.Id, count.Date, postLines, Note: count.Number), ct).ConfigureAwait(false);
        if (!posted.Success)
        {
            return InventoryResult.Fail(posted.ErrorCode!, posted.ErrorMessage!);
        }

        count.Status = CountStatus.Posted;
        count.PostedAtUtc = clock.UtcNow.UtcDateTime;
        count.PostedBy = actor.UserId;
        return InventoryResult.Ok(count.Id);
    }, ct);

    public Task<InventoryResult> CancelAsync(Guid id, CancellationToken ct = default) => InventoryTransaction.RunAsync(db, async () =>
    {
        var count = await db.Set<StockCount>().FirstOrDefaultAsync(c => c.Id == id, ct).ConfigureAwait(false);
        if (count is not { Status: CountStatus.Counting })
        {
            return InventoryResult.Fail("count.status", "This count is closed.");
        }

        count.Status = CountStatus.Cancelled;
        return InventoryResult.Ok(id);
    }, ct);

    // ---- read -------------------------------------------------------------------------------

    public async Task<IReadOnlyList<CountSummary>> ListAsync(IReadOnlyCollection<Guid> warehouses, CancellationToken ct = default)
    {
        var rows = await db.Set<StockCount>().AsNoTracking().Where(c => warehouses.Contains(c.WarehouseId))
            .OrderByDescending(c => c.Date).ThenByDescending(c => c.Number).Take(200).ToListAsync(ct).ConfigureAwait(false);
        var ids = rows.Select(c => c.Id).ToList();
        var stats = await db.Set<StockCountLine>().Where(l => ids.Contains(l.CountId)).GroupBy(l => l.CountId)
            .Select(g => new
            {
                g.Key,
                Lines = g.Count(),
                Counted = g.Count(l => l.CountedQty != null),
                Differences = g.Count(l => l.CountedQty != null && l.CountedQty != l.SystemQty),
            })
            .ToDictionaryAsync(x => x.Key, ct).ConfigureAwait(false);
        var names = await db.Set<Warehouse>().AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Name, ct).ConfigureAwait(false);
        return rows.Select(c =>
        {
            var s = stats.GetValueOrDefault(c.Id);
            return new CountSummary(c.Id, c.Number, c.Date, names.GetValueOrDefault(c.WarehouseId) ?? "?", (int)c.Status, s?.Lines ?? 0, s?.Counted ?? 0, s?.Differences ?? 0, c.Note, c.WarehouseId);
        }).ToList();
    }

    public async Task<CountDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var found = await ListByIdAsync(id, ct).ConfigureAwait(false);
        var summary = found.Count > 0 ? found[0] : null;
        if (summary is null)
        {
            return null;
        }

        var lines = await db.Set<StockCountLine>().AsNoTracking().Where(l => l.CountId == id).ToListAsync(ct).ConfigureAwait(false);
        var productIds = lines.Select(l => l.ProductId).Distinct().ToList();
        var products = await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        var symbols = await db.Set<Unit>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Symbol, ct).ConfigureAwait(false);
        var lotIds = lines.Where(l => l.LotId != Guid.Empty).Select(l => l.LotId).ToList();
        var lots = await db.Set<Lot>().AsNoTracking().Where(l => lotIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.LotNo, ct).ConfigureAwait(false);
        var variantLabels = await db.Set<Variant>().AsNoTracking().Where(v => productIds.Contains(v.ProductId)).ToDictionaryAsync(v => v.Id, v => v.Label, ct).ConfigureAwait(false);
        return new CountDto(summary, lines.Select(l =>
            {
                var p = products[l.ProductId];
                return new CountLineDto(l.Id, p.Id, p.Code, p.Name, symbols.GetValueOrDefault(p.BaseUnitId) ?? "?",
                    l.LotId == Guid.Empty ? null : lots.GetValueOrDefault(l.LotId), l.SystemQty, l.CountedQty, (int)p.Tracking,
                    l.VariantId == Guid.Empty ? null : variantLabels.GetValueOrDefault(l.VariantId));
            })
            .OrderBy(l => l.Product, StringComparer.CurrentCultureIgnoreCase).ThenBy(l => l.LotNo, StringComparer.Ordinal).ToList());
    }

    private async Task<IReadOnlyList<CountSummary>> ListByIdAsync(Guid id, CancellationToken ct)
    {
        var warehouse = await db.Set<StockCount>().Where(c => c.Id == id).Select(c => c.WarehouseId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return warehouse == Guid.Empty ? [] : (await ListAsync([warehouse], ct).ConfigureAwait(false)).Where(c => c.Id == id).ToList();
    }

    private async Task<HashSet<Guid>> SubtreeAsync(Guid root, CancellationToken ct)
    {
        var all = await db.Set<Category>().AsNoTracking().Select(c => new { c.Id, c.ParentId }).ToListAsync(ct).ConfigureAwait(false);
        var result = new HashSet<Guid> { root };
        var added = true;
        while (added)
        {
            added = false;
            foreach (var c in all.Where(c => c.ParentId is { } parent && result.Contains(parent) && !result.Contains(c.Id)))
            {
                result.Add(c.Id);
                added = true;
            }
        }

        return result;
    }
}
