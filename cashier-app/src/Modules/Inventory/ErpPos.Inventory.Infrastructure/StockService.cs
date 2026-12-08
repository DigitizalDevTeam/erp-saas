using System.Globalization;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>One stock change for <see cref="StockService.PostAsync"/>. <paramref name="Qty"/> is in base units: + in, − out.</summary>
/// <param name="UnitCost">Cost per base unit for stock in (null = current average / product cost).</param>
/// <param name="LotNo">Stock in: the lot received. Stock out: take only from this lot (null = by the lot policy).</param>
/// <param name="Serials">Serial numbers moved (required for serial-tracked products; one per unit).</param>
public sealed record StockLine(
    Guid WarehouseId,
    Guid ProductId,
    decimal Qty,
    decimal? UnitCost = null,
    Guid? SourceLineId = null,
    string? LotNo = null,
    DateOnly? ExpiryDate = null,
    IReadOnlyList<string>? Serials = null,
    Guid VariantId = default);

/// <param name="NegativeApprovalId">A manager approval that lets untracked stock go below zero.</param>
public sealed record StockPosting(MovementType Type, string SourceType, Guid SourceId, DateOnly Date, IReadOnlyList<StockLine> Lines,
    Guid? NegativeApprovalId = null, string? Note = null);

public sealed record StockPostResult(bool Success, string? ErrorCode, string? ErrorMessage, IReadOnlyList<StockMovement> Movements)
{
    public static StockPostResult Fail(string code, string message) => new(false, code, message, []);
}

/// <summary>
/// The only writer of stock (PRODUCTS-INVENTORY §3.1). Every change becomes ledger movements, and
/// the balances, average cost, lots and serials are updated with them in the caller's unit of
/// work, so the ledger and the balances can't disagree. Nothing is ever clamped silently: short
/// stock is refused with a clear message unless negative stock is allowed (fixes P3).
/// Callers save (inside their transaction) after a successful post.
/// </summary>
public sealed class StockService(ErpPosDbContext db, IClock clock, ICurrentActor actor, LowStockMonitor? monitor = null)
{
    public async Task<StockPostResult> PostAsync(StockPosting posting, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(posting);
        var movements = new List<StockMovement>();
        foreach (var line in posting.Lines)
        {
            if (line.Qty == 0)
            {
                continue;
            }

            var product = await db.Set<Product>().FirstOrDefaultAsync(p => p.Id == line.ProductId && !p.IsDeleted, ct).ConfigureAwait(false);
            var warehouse = await db.Set<Warehouse>().FirstOrDefaultAsync(w => w.Id == line.WarehouseId && !w.IsDeleted, ct).ConfigureAwait(false);
            if (product is null || warehouse is null)
            {
                return StockPostResult.Fail("stock.unknown", "Unknown product or warehouse.");
            }

            if (!product.TrackStock)
            {
                continue; // services, kits, dishes: their components move (resolver, part 4)
            }

            var result = line.Qty > 0
                ? await PostInAsync(posting, line, product, ct).ConfigureAwait(false)
                : await PostOutAsync(posting, line, product, warehouse, ct).ConfigureAwait(false);
            if (!result.Success)
            {
                return result;
            }

            movements.AddRange(result.Movements);
        }

        return new StockPostResult(true, null, null, movements);
    }

    // ---- in ---------------------------------------------------------------------------------

    private async Task<StockPostResult> PostInAsync(StockPosting posting, StockLine line, Product product, CancellationToken ct)
    {
        var cost = await CostAsync(line.WarehouseId, product.Id, line.VariantId, ct).ConfigureAwait(false);
        var unitCost = Math.Round(line.UnitCost ?? (cost.AvgCost > 0 ? cost.AvgCost : product.CostPrice), Money.StoragePrecision);
        var lotId = Guid.Empty;
        if (product.Tracking == StockTracking.Lot)
        {
            if (string.IsNullOrWhiteSpace(line.LotNo))
            {
                return StockPostResult.Fail("stock.lot_required", $"{product.Name}: enter the lot number.");
            }

            lotId = (await LotAsync(product.Id, line.VariantId, line.LotNo, line.ExpiryDate, create: true, ct).ConfigureAwait(false))!.Id;
        }

        var movements = new List<StockMovement>();
        if (product.Tracking == StockTracking.Serial)
        {
            var serials = Clean(line.Serials);
            if (line.Qty != decimal.Truncate(line.Qty) || serials.Count != (int)line.Qty)
            {
                return StockPostResult.Fail("stock.serial_count", $"{product.Name}: enter one serial number per unit ({line.Qty:0.##}).");
            }

            foreach (var value in serials)
            {
                var serial = await db.Set<SerialUnit>().FirstOrDefaultAsync(s => s.ProductId == product.Id && s.Value == value, ct).ConfigureAwait(false);
                // A serial on its way between warehouses (reserved) may only come in through a transfer.
                if (serial is { Status: SerialStatus.InStock } || (serial is { Status: SerialStatus.Reserved } && posting.Type != MovementType.TransferIn))
                {
                    return StockPostResult.Fail("stock.serial_in_stock", $"{product.Name}: serial {value} is already in stock.");
                }

                if (serial is null)
                {
                    serial = new SerialUnit(product.Id, line.VariantId, value);
                    db.Add(serial);
                }

                serial.Status = SerialStatus.InStock;
                serial.WarehouseId = line.WarehouseId;
                serial.WarrantyEnd = product.WarrantyDays is { } days ? posting.Date.AddDays(days) : null;
                movements.Add(await AddMovementAsync(posting, line, product.Id, lotId, 1, unitCost, serial.Id, ct).ConfigureAwait(false));
            }
        }
        else
        {
            movements.Add(await AddMovementAsync(posting, line, product.Id, lotId, line.Qty, unitCost, null, ct).ConfigureAwait(false));
        }

        // Moving weighted average per warehouse (decision 11).
        var newQty = cost.QtyOnHand + line.Qty;
        cost.AvgCost = cost.QtyOnHand <= 0 || newQty <= 0
            ? unitCost
            : Math.Round(((cost.QtyOnHand * cost.AvgCost) + (line.Qty * unitCost)) / newQty, Money.StoragePrecision);
        cost.QtyOnHand = newQty;
        return new StockPostResult(true, null, null, movements);
    }

    // ---- out --------------------------------------------------------------------------------

    private async Task<StockPostResult> PostOutAsync(StockPosting posting, StockLine line, Product product, Warehouse warehouse, CancellationToken ct)
    {
        var need = -line.Qty;
        var cost = await CostAsync(line.WarehouseId, product.Id, line.VariantId, ct).ConfigureAwait(false);
        var unitCost = cost.AvgCost > 0 ? cost.AvgCost : product.CostPrice;
        var movements = new List<StockMovement>();

        if (product.Tracking == StockTracking.Serial)
        {
            var serials = Clean(line.Serials);
            if (need != decimal.Truncate(need) || serials.Count != (int)need)
            {
                return StockPostResult.Fail("stock.serial_count", $"{product.Name}: choose one serial number per unit ({need:0.##}).");
            }

            foreach (var value in serials)
            {
                var serial = await db.Set<SerialUnit>().FirstOrDefaultAsync(s => s.ProductId == product.Id && s.Value == value, ct).ConfigureAwait(false);
                if (serial is not { Status: SerialStatus.InStock } || serial.WarehouseId != line.WarehouseId)
                {
                    return StockPostResult.Fail("stock.serial_not_here", $"{product.Name}: serial {value} is not in stock in {warehouse.Name}.");
                }

                serial.Status = SerialStatusAfterOut(posting.Type);
                serial.WarehouseId = serial.Status == SerialStatus.InStock ? serial.WarehouseId : null;
                serial.SoldSourceId = posting.SourceId;
                movements.Add(await AddMovementAsync(posting, line, product.Id, Guid.Empty, -1, unitCost, serial.Id, ct).ConfigureAwait(false));
            }
        }
        else if (product.Tracking == StockTracking.Lot)
        {
            // Lots can never go negative: take from the chosen lot, or by FEFO / FIFO / LIFO.
            var candidates = await LotsWithStockAsync(line.WarehouseId, product, line.VariantId, line.LotNo, ct).ConfigureAwait(false);
            var available = candidates.Sum(c => c.Qty);
            if (available < need)
            {
                return Short(product, warehouse, available, need, line.LotNo);
            }

            foreach (var (lot, qty) in candidates)
            {
                if (need <= 0)
                {
                    break;
                }

                var take = Math.Min(qty, need);
                movements.Add(await AddMovementAsync(posting, line, product.Id, lot.Id, -take, unitCost, null, ct).ConfigureAwait(false));
                need -= take;
            }
        }
        else
        {
            var balance = await BalanceAsync(line.WarehouseId, product.Id, line.VariantId, Guid.Empty, ct).ConfigureAwait(false);
            var mayGoNegative = product.AllowNegative || warehouse.AllowNegative == true || posting.NegativeApprovalId is not null;
            if (balance.QtyOnHand < need && !mayGoNegative)
            {
                return Short(product, warehouse, Math.Max(0, balance.QtyOnHand), need, null);
            }

            var movement = await AddMovementAsync(posting, line, product.Id, Guid.Empty, -need, unitCost, null, ct).ConfigureAwait(false);
            if (balance.QtyOnHand < 0)
            {
                movement.NegativeApprovalId = posting.NegativeApprovalId;
            }

            movements.Add(movement);
        }

        cost.QtyOnHand += line.Qty;
        return new StockPostResult(true, null, null, movements);
    }

    // ---- reversal ---------------------------------------------------------------------------

    /// <summary>
    /// Undoes everything a document posted, movement by movement: the same lots, the same serials,
    /// the same cost (§3.1 "reversal, not restore"). Refused when stock that came in has already
    /// gone out again (and negative stock isn't allowed).
    /// </summary>
    public async Task<StockPostResult> ReverseAsync(string sourceType, Guid sourceId, DateOnly date, CancellationToken ct = default)
    {
        var originals = await db.Set<StockMovement>()
            .Where(m => m.SourceType == sourceType && m.SourceId == sourceId && m.ReversalOfId == null)
            .OrderByDescending(m => m.PostedAtUtc).ThenByDescending(m => m.Qty) // undo newest first; within one posting, ins before outs
            .ToListAsync(ct).ConfigureAwait(false);
        var reversed = await db.Set<StockMovement>().Where(m => m.ReversalOfId != null && originals.Select(o => o.Id).Contains(m.ReversalOfId.Value))
            .Select(m => m.ReversalOfId!.Value).ToListAsync(ct).ConfigureAwait(false);
        var movements = new List<StockMovement>();
        foreach (var original in originals.Where(o => !reversed.Contains(o.Id)))
        {
            var product = await db.Set<Product>().FirstAsync(p => p.Id == original.ProductId, ct).ConfigureAwait(false);
            var warehouse = await db.Set<Warehouse>().FirstAsync(w => w.Id == original.WarehouseId, ct).ConfigureAwait(false);
            var balance = await BalanceAsync(original.WarehouseId, original.ProductId, original.VariantId, original.LotId, ct).ConfigureAwait(false);
            var tracked = product.Tracking != StockTracking.None;
            if (original.Qty > 0 && balance.QtyOnHand < original.Qty && (tracked || !(product.AllowNegative || warehouse.AllowNegative == true)))
            {
                return StockPostResult.Fail("stock.already_used", $"{product.Name}: {original.Qty:0.###} came in, but only {Math.Max(0, balance.QtyOnHand):0.###} is left in {warehouse.Name}.");
            }

            if (original.SerialId is { } serialId)
            {
                var serial = await db.Set<SerialUnit>().FirstAsync(s => s.Id == serialId, ct).ConfigureAwait(false);
                if (original.Qty > 0 && (serial.Status != SerialStatus.InStock || serial.WarehouseId != original.WarehouseId))
                {
                    return StockPostResult.Fail("stock.already_used", $"{product.Name}: serial {serial.Value} has already left {warehouse.Name}.");
                }

                serial.Status = original.Qty > 0 ? SerialStatus.Returned : SerialStatus.InStock;
                serial.WarehouseId = original.Qty > 0 ? null : original.WarehouseId;
                serial.SoldSourceId = null;
            }

            var reversal = new StockMovement(date, clock.UtcNow.UtcDateTime, original.WarehouseId, original.ProductId, original.VariantId, original.LotId,
                -original.Qty, original.UnitCost, original.MovementType, original.SourceType, original.SourceId)
            {
                ReversalOfId = original.Id,
                SerialId = original.SerialId,
                SourceLineId = original.SourceLineId,
                UserId = actor.UserId,
            };
            db.Add(reversal);
            balance.QtyOnHand -= original.Qty;
            balance.LastMovementId = reversal.Id;

            var cost = await CostAsync(original.WarehouseId, original.ProductId, original.VariantId, ct).ConfigureAwait(false);
            var remaining = cost.QtyOnHand - original.Qty;
            if (original.Qty > 0 && remaining > 0)
            {
                // Take the reversed goods out of the average at the cost they came in with.
                cost.AvgCost = Math.Round(((cost.QtyOnHand * cost.AvgCost) - (original.Qty * original.UnitCost)) / remaining, Money.StoragePrecision);
            }

            cost.QtyOnHand = remaining;
            movements.Add(reversal);
        }

        return new StockPostResult(true, null, null, movements);
    }

    // ---- checks -----------------------------------------------------------------------------

    /// <summary>Ledger vs balances, key by key (the nightly consistency check, §3.5). Empty = all good.</summary>
    public async Task<IReadOnlyList<string>> FindDifferencesAsync(CancellationToken ct = default)
    {
        var sums = await db.Set<StockMovement>()
            .GroupBy(m => new { m.WarehouseId, m.ProductId, m.VariantId, m.LotId })
            .Select(g => new { g.Key.WarehouseId, g.Key.ProductId, g.Key.VariantId, g.Key.LotId, Qty = g.Sum(m => m.Qty) })
            .ToListAsync(ct).ConfigureAwait(false);
        var balances = await db.Set<StockBalance>().AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var problems = new List<string>();
        foreach (var s in sums)
        {
            var b = balances.FirstOrDefault(x => x.WarehouseId == s.WarehouseId && x.ProductId == s.ProductId && x.VariantId == s.VariantId && x.LotId == s.LotId);
            if (b is null || b.QtyOnHand != s.Qty)
            {
                problems.Add(string.Create(CultureInfo.InvariantCulture, $"product {s.ProductId} warehouse {s.WarehouseId} lot {s.LotId}: ledger {s.Qty}, balance {b?.QtyOnHand}"));
            }
        }

        problems.AddRange(balances.Where(b => b.QtyOnHand != 0 && !sums.Any(s => s.WarehouseId == b.WarehouseId && s.ProductId == b.ProductId && s.VariantId == b.VariantId && s.LotId == b.LotId))
            .Select(b => string.Create(CultureInfo.InvariantCulture, $"product {b.ProductId} warehouse {b.WarehouseId}: balance {b.QtyOnHand} without movements")));
        return problems;
    }

    // ---- helpers ----------------------------------------------------------------------------

    private async Task<StockMovement> AddMovementAsync(StockPosting posting, StockLine line, Guid productId, Guid lotId, decimal qty, decimal unitCost, Guid? serialId, CancellationToken ct)
    {
        var movement = new StockMovement(posting.Date, clock.UtcNow.UtcDateTime, line.WarehouseId, productId, line.VariantId, lotId, qty, unitCost,
            posting.Type, posting.SourceType, posting.SourceId)
        {
            SourceLineId = line.SourceLineId,
            SerialId = serialId,
            UserId = actor.UserId,
            Note = posting.Note,
        };
        db.Add(movement);
        if (monitor is not null)
        {
            await monitor.TouchAsync(line.WarehouseId, productId, line.VariantId, ct).ConfigureAwait(false);
        }

        var balance = await BalanceAsync(line.WarehouseId, productId, line.VariantId, lotId, ct).ConfigureAwait(false);
        balance.QtyOnHand += qty;
        balance.LastMovementId = movement.Id;
        return movement;
    }

    /// <summary>Balance row for the key, created when missing (also finds rows added earlier in this unit of work).</summary>
    private async Task<StockBalance> BalanceAsync(Guid warehouseId, Guid productId, Guid variantId, Guid lotId, CancellationToken ct)
    {
        var row = db.Set<StockBalance>().Local.FirstOrDefault(b => b.WarehouseId == warehouseId && b.ProductId == productId && b.VariantId == variantId && b.LotId == lotId)
            ?? await db.Set<StockBalance>().FirstOrDefaultAsync(b => b.WarehouseId == warehouseId && b.ProductId == productId && b.VariantId == variantId && b.LotId == lotId, ct).ConfigureAwait(false);
        if (row is null)
        {
            row = new StockBalance(warehouseId, productId, variantId, lotId);
            db.Add(row);
        }

        return row;
    }

    private async Task<StockCost> CostAsync(Guid warehouseId, Guid productId, Guid variantId, CancellationToken ct)
    {
        var row = db.Set<StockCost>().Local.FirstOrDefault(c => c.WarehouseId == warehouseId && c.ProductId == productId && c.VariantId == variantId)
            ?? await db.Set<StockCost>().FirstOrDefaultAsync(c => c.WarehouseId == warehouseId && c.ProductId == productId && c.VariantId == variantId, ct).ConfigureAwait(false);
        if (row is null)
        {
            row = new StockCost(warehouseId, productId, variantId);
            db.Add(row);
        }

        return row;
    }

    private async Task<Lot?> LotAsync(Guid productId, Guid variantId, string lotNo, DateOnly? expiry, bool create, CancellationToken ct)
    {
        var no = lotNo.Trim().ToUpperInvariant();
        var lot = db.Set<Lot>().Local.FirstOrDefault(l => l.ProductId == productId && l.VariantId == variantId && l.LotNo == no)
            ?? await db.Set<Lot>().FirstOrDefaultAsync(l => l.ProductId == productId && l.VariantId == variantId && l.LotNo == no, ct).ConfigureAwait(false);
        if (lot is null && create)
        {
            lot = new Lot(productId, variantId, no, null, expiry);
            db.Add(lot);
        }
        else if (lot is not null && expiry is not null && lot.ExpiryDate is null)
        {
            lot.ExpiryDate = expiry;
        }

        return lot;
    }

    /// <summary>Lots with stock here, in the order they should go out.</summary>
    private async Task<List<(Lot Lot, decimal Qty)>> LotsWithStockAsync(Guid warehouseId, Product product, Guid variantId, string? onlyLot, CancellationToken ct)
    {
        // Saved balances plus ones changed earlier in this unit of work (e.g. goods just put in transit),
        // judged on their current, unsaved quantity.
        var balances = (await db.Set<StockBalance>()
                .Where(b => b.WarehouseId == warehouseId && b.ProductId == product.Id && b.VariantId == variantId && b.LotId != Guid.Empty)
                .ToListAsync(ct).ConfigureAwait(false))
            .Concat(db.Set<StockBalance>().Local.Where(b => b.WarehouseId == warehouseId && b.ProductId == product.Id && b.VariantId == variantId && b.LotId != Guid.Empty))
            .DistinctBy(b => b.Id).Where(b => b.QtyOnHand > 0).ToList();
        var lotIds = balances.Select(b => b.LotId).ToList();
        var lots = (await db.Set<Lot>().Where(l => lotIds.Contains(l.Id)).ToListAsync(ct).ConfigureAwait(false))
            .Concat(db.Set<Lot>().Local.Where(l => lotIds.Contains(l.Id)))
            .DistinctBy(l => l.Id).ToDictionary(l => l.Id);
        var list = balances.Where(b => lots.ContainsKey(b.LotId)).Select(b => (Lot: lots[b.LotId], Qty: b.QtyOnHand)).ToList();
        if (!string.IsNullOrWhiteSpace(onlyLot))
        {
            var no = onlyLot.Trim().ToUpperInvariant();
            return list.Where(x => x.Lot.LotNo == no).ToList();
        }

        return product.LotPolicy switch
        {
            LotPolicy.Fefo => list.OrderBy(x => x.Lot.ExpiryDate ?? DateOnly.MaxValue).ThenBy(x => x.Lot.CreatedAtUtc).ToList(),
            LotPolicy.Lifo => list.OrderByDescending(x => x.Lot.CreatedAtUtc).ToList(),
            _ => list.OrderBy(x => x.Lot.CreatedAtUtc).ToList(),
        };
    }

    private static SerialStatus SerialStatusAfterOut(MovementType type) => type switch
    {
        MovementType.Sale or MovementType.PosSale => SerialStatus.Sold,
        MovementType.TransferOut => SerialStatus.Reserved,
        MovementType.PurchaseReturn => SerialStatus.Returned,
        _ => SerialStatus.Scrapped,
    };

    private static StockPostResult Short(Product product, Warehouse warehouse, decimal available, decimal need, string? lot) =>
        StockPostResult.Fail("stock.short", string.Create(CultureInfo.InvariantCulture,
            $"{product.Name}: only {available:0.###} left in {warehouse.Name}{(lot is null ? string.Empty : $" (lot {lot})")}, {need:0.###} needed."));

    private static List<string> Clean(IReadOnlyList<string>? serials) =>
        (serials ?? []).Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).Distinct().ToList();
}

/// <summary>Converts quantities to a product's stock unit (product-specific conversions first, then global, either direction).</summary>
public sealed class UnitConverter(ErpPosDbContext db)
{
    public async Task<decimal?> ToBaseAsync(Guid productId, Guid fromUnitId, decimal qty, CancellationToken ct = default)
    {
        var baseUnit = await db.Set<Product>().Where(p => p.Id == productId).Select(p => p.BaseUnitId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (baseUnit == Guid.Empty)
        {
            return null;
        }

        if (fromUnitId == baseUnit)
        {
            return qty;
        }

        var conversions = await db.Set<UnitConversion>().AsNoTracking()
            .Where(c => !c.IsDeleted && (c.ProductId == null || c.ProductId == productId)
                && ((c.FromUnitId == fromUnitId && c.ToUnitId == baseUnit) || (c.FromUnitId == baseUnit && c.ToUnitId == fromUnitId)))
            .OrderByDescending(c => c.ProductId != null)
            .ToListAsync(ct).ConfigureAwait(false);
        var c = conversions.FirstOrDefault();
        if (c is null || c.Factor <= 0)
        {
            return null;
        }

        var result = c.FromUnitId == fromUnitId ? qty * c.Factor : qty / c.Factor;
        return Math.Round(result, Quantity.StoragePrecision);
    }
}
