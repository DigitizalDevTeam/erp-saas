using ErpPos.SharedKernel;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>
/// Stock for sales documents (<see cref="IStockGateway"/>): pricing of a line, issuing through the
/// consumption resolver (options, kits, recipes — the same code the availability check uses),
/// voids and partial returns that reverse the exact original movements.
/// </summary>
public sealed class StockGateway(ErpPosDbContext db, StockService stock, ConsumptionResolver resolver) : IStockGateway
{
    public async Task<IReadOnlyList<Guid>> SellingWarehousesAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        await db.Set<Warehouse>().AsNoTracking().Where(w => w.BranchId == branchId && w.IsActive && w.AllowSales && !w.IsDeleted)
            .OrderBy(w => w.Sort).ThenBy(w => w.Name).Select(w => w.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<Guid> EnsureSellingWarehouseAsync(Guid branchId, string branchCode, string branchName, CancellationToken cancellationToken = default)
    {
        if ((await SellingWarehousesAsync(branchId, cancellationToken).ConfigureAwait(false)) is [var first, ..])
        {
            return first;
        }

        // Same default as InventorySetupService.EnsureDefaultsAsync gives every branch at server start.
        var code = $"{branchCode}-A".ToUpperInvariant(); // warehouse codes are stored upper-case
        if (await db.Set<Warehouse>().AnyAsync(w => w.Code == code, cancellationToken).ConfigureAwait(false))
        {
            code = $"{branchCode}-{Guid.NewGuid().ToString("N")[..4]}";
        }

        var store = new Warehouse(code, $"Store {branchName}", branchId, WarehouseKind.Store);
        db.Add(store);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return store.Id;
    }

    public async Task<ProductPricing?> PricingAsync(Guid productId, Guid? variantId, IReadOnlyList<ChosenOption>? options, Guid warehouseId, CancellationToken cancellationToken = default)
    {
        var p = await db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == productId && !x.IsDeleted, cancellationToken).ConfigureAwait(false);
        if (p is null)
        {
            return null;
        }

        var v = variantId is { } vid
            ? await db.Set<Variant>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == vid && x.ProductId == productId, cancellationToken).ConfigureAwait(false)
            : null;
        var price = v?.SalePrice ?? p.SalePrice;
        var optionsPrice = 0m;
        if (options is { Count: > 0 })
        {
            var ids = options.Select(o => o.ChoiceId).ToList();
            var groups = await db.Set<OptionGroup>().AsNoTracking().Where(g => g.ProductId == productId).Select(g => g.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            var choices = await db.Set<OptionChoice>().AsNoTracking().Where(c => ids.Contains(c.Id) && groups.Contains(c.GroupId))
                .ToDictionaryAsync(c => c.Id, cancellationToken).ConfigureAwait(false);
            optionsPrice = options.Sum(o => (choices.GetValueOrDefault(o.ChoiceId)?.Price ?? 0) * o.Qty);
            price += optionsPrice;
        }

        var avg = await db.Set<StockCost>().AsNoTracking()
            .Where(c => c.WarehouseId == warehouseId && c.ProductId == productId && c.VariantId == (variantId ?? Guid.Empty))
            .Select(c => (decimal?)c.AvgCost).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        // Kitchen / bar: the product's own zone, else its category's (PRODUCTS-INVENTORY §3.5).
        var zone = p.ProductionZone != ProductionZone.None || p.CategoryId is null ? p.ProductionZone
            : await db.Set<Category>().AsNoTracking().Where(c => c.Id == p.CategoryId).Select(c => c.ProductionZone).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var taxes = await db.Set<ProductTax>().AsNoTracking().Where(t => t.ProductId == productId && !t.IsDeleted)
            .Select(t => t.TaxCodeId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ProductPricing(p.Id, v?.Id, v?.Code ?? p.Code, v is null ? p.Name : $"{p.Name} · {v.Label}", (int)p.Kind, price, p.PriceIncludesTax,
            taxes, p.SaleUnitId ?? p.BaseUnitId, avg is > 0 ? avg.Value : v?.CostPrice ?? p.CostPrice, p.TrackStock, p.IsActive && (v?.IsActive ?? true), optionsPrice,
            (int)zone, p.PrepMinutes);
    }

    public async Task<SaleStockResult> IssueAsync(SaleStockRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var lines = new List<StockLine>();
        foreach (var l in request.Lines)
        {
            var resolved = await resolver.ResolveAsync(l.Line, cancellationToken).ConfigureAwait(false);
            if (!resolved.Success)
            {
                return SaleStockResult.Fail(resolved.ErrorCode ?? "resolve.failed", resolved.ErrorMessage ?? "The line can't be resolved.");
            }

            lines.AddRange(resolved.Consumptions.Where(c => c.Qty != 0)
                .Select(c => new StockLine(l.WarehouseId, c.ProductId, -c.Qty, null, l.SourceLineId, VariantId: c.VariantId ?? Guid.Empty)));
        }

        var type = request.Internal ? MovementType.InternalConsumption : MovementType.PosSale;
        var posted = await stock.PostAsync(new StockPosting(type, request.SourceType, request.SourceId, request.Date, lines, request.NegativeApprovalId), cancellationToken)
            .ConfigureAwait(false);
        return posted.Success
            ? new SaleStockResult(true, null, null, CostByLine(posted.Movements))
            : SaleStockResult.Fail(posted.ErrorCode ?? "stock.failed", posted.ErrorMessage ?? "Stock could not be updated.");
    }

    public async Task<SaleStockResult> ReceiveAsync(ReceiveStockRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var units = new UnitConverter(db);
        var lines = new List<StockLine>();
        var cost = new Dictionary<Guid, decimal>();
        foreach (var l in request.Lines)
        {
            if (l.Qty <= 0 || l.UnitCost < 0)
            {
                return SaleStockResult.Fail("stock.qty", "Received quantities must be above zero and costs not negative.");
            }

            if (await units.ToBaseAsync(l.ProductId, l.UnitId, l.Qty, cancellationToken).ConfigureAwait(false) is not { } baseQty || baseQty <= 0)
            {
                return SaleStockResult.Fail("stock.unit", "The unit can't be converted to the product's base unit.");
            }

            var unitCost = Math.Round(l.UnitCost * l.Qty / baseQty, Money.StoragePrecision);
            lines.Add(new StockLine(request.WarehouseId, l.ProductId, baseQty, unitCost, l.SourceLineId, string.IsNullOrWhiteSpace(l.LotNo) ? null : l.LotNo.Trim().ToUpperInvariant(),
                l.ExpiryDate, l.Serials, l.VariantId ?? Guid.Empty));
            cost[l.SourceLineId] = cost.GetValueOrDefault(l.SourceLineId) + Math.Round(baseQty * unitCost, Money.StoragePrecision);
        }

        var posted = await stock.PostAsync(new StockPosting(MovementType.PurchaseReceipt, request.SourceType, request.SourceId, request.BusinessDate, lines,
            Note: request.Note), cancellationToken).ConfigureAwait(false);
        return posted.Success ? new SaleStockResult(true, null, null, cost) : SaleStockResult.Fail(posted.ErrorCode!, posted.ErrorMessage!);
    }

    public async Task<SaleStockResult> ReverseAsync(string sourceType, Guid sourceId, DateOnly businessDate, CancellationToken cancellationToken = default)
    {
        var posted = await stock.ReverseAsync(sourceType, sourceId, businessDate, cancellationToken).ConfigureAwait(false);
        return posted.Success
            ? new SaleStockResult(true, null, null, CostByLine(posted.Movements, sign: 1))
            : SaleStockResult.Fail(posted.ErrorCode ?? "stock.failed", posted.ErrorMessage ?? "Stock could not be updated.");
    }

    public async Task<SaleStockResult> ReturnAsync(string originalSourceType, Guid originalSourceId, string returnSourceType, Guid returnId, DateOnly businessDate,
        IReadOnlyList<ReturnStockLine> lines, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var originalIds = lines.Select(l => (Guid?)l.OriginalLineId).ToList();
        // Both directions: an ingredient swapped in the kitchen came partly back already, so only the net quantity returns.
        var all = await db.Set<StockMovement>().AsNoTracking()
            .Where(m => m.SourceType == originalSourceType && m.SourceId == originalSourceId && originalIds.Contains(m.SourceLineId) && m.ReversalOfId == null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var originals = all.Where(m => m.Qty < 0).ToList();
        var lotIds = originals.Where(m => m.LotId != Guid.Empty).Select(m => m.LotId).Distinct().ToList();
        var lots = await db.Set<Lot>().AsNoTracking().Where(l => lotIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken).ConfigureAwait(false);
        var serialIds = originals.Where(m => m.SerialId != null).Select(m => m.SerialId!.Value).ToList();
        var serials = await db.Set<SerialUnit>().AsNoTracking().Where(s => serialIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Value, cancellationToken).ConfigureAwait(false);

        var back = new List<StockLine>();
        foreach (var r in lines)
        {
            var moved = originals.Where(m => m.SourceLineId == r.OriginalLineId).ToList();
            var serialMoves = moved.Where(m => m.SerialId != null).ToList();
            foreach (var group in moved.Where(m => m.SerialId == null).GroupBy(m => (m.WarehouseId, m.ProductId, m.VariantId, m.LotId)))
            {
                var cameBack = all.Where(m => m.Qty > 0 && m.SourceLineId == r.OriginalLineId && m.SerialId == null && m.WarehouseId == group.Key.WarehouseId
                                              && m.ProductId == group.Key.ProductId && m.VariantId == group.Key.VariantId && m.LotId == group.Key.LotId).Sum(m => m.Qty);
                var qty = Math.Round((-group.Sum(m => m.Qty) - cameBack) * r.Fraction, 6);
                var cost = group.Sum(m => m.TotalCost) / group.Sum(m => m.Qty);
                if (qty > 0)
                {
                    var lot = lots.GetValueOrDefault(group.Key.LotId);
                    back.Add(new StockLine(group.Key.WarehouseId, group.Key.ProductId, qty, cost, r.ReturnLineId, lot?.LotNo, lot?.ExpiryDate, VariantId: group.Key.VariantId));
                }
            }

            // Serial items come back one by one: the first ones sold on the line.
            var count = (int)Math.Round(serialMoves.Count * r.Fraction, MidpointRounding.AwayFromZero);
            foreach (var m in serialMoves.Take(count))
            {
                back.Add(new StockLine(m.WarehouseId, m.ProductId, 1, m.UnitCost, r.ReturnLineId, null, null, [serials[m.SerialId!.Value]], m.VariantId));
            }
        }

        var posted = await stock.PostAsync(new StockPosting(MovementType.SaleReturn, returnSourceType, returnId, businessDate, back), cancellationToken).ConfigureAwait(false);
        return posted.Success
            ? new SaleStockResult(true, null, null, CostByLine(posted.Movements, sign: 1))
            : SaleStockResult.Fail(posted.ErrorCode ?? "stock.failed", posted.ErrorMessage ?? "Stock could not be updated.");
    }

    public async Task<IReadOnlyList<IssuedStockDto>> IssuedAsync(string sourceType, Guid sourceId, CancellationToken cancellationToken = default)
    {
        var moves = await db.Set<StockMovement>().AsNoTracking().Where(m => m.SourceType == sourceType && m.SourceId == sourceId)
            .Select(m => new { m.ProductId, m.WarehouseId, m.Qty }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var net = moves.GroupBy(m => (m.ProductId, m.WarehouseId)).Select(g => (g.Key.ProductId, g.Key.WarehouseId, Qty: -g.Sum(m => m.Qty))).Where(x => x.Qty > 0).ToList();
        var ids = net.Select(x => x.ProductId).ToList();
        var products = await db.Set<Product>().AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken).ConfigureAwait(false);
        var units = await db.Set<Unit>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Symbol, cancellationToken).ConfigureAwait(false);
        return net.Where(x => products.ContainsKey(x.ProductId)).Select(x =>
        {
            var p = products[x.ProductId];
            return new IssuedStockDto(p.Id, p.Code, p.Name, x.WarehouseId, Math.Round(x.Qty, 6), units.GetValueOrDefault(p.BaseUnitId) ?? "");
        }).OrderBy(x => x.Name).ToList();
    }

    public async Task<SaleStockResult> SubstituteAsync(SubstituteStockRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Qty <= 0 || request.FromProductId == request.ToProductId)
        {
            return SaleStockResult.Fail("stock.substitute", "Choose another ingredient and a quantity.");
        }

        var taken = await db.Set<StockMovement>().AsNoTracking()
            .Where(m => m.SourceType == request.SourceType && m.SourceId == request.SourceId && m.ProductId == request.FromProductId)
            .Select(m => new { m.WarehouseId, m.Qty, m.TotalCost }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var out_ = taken.Where(m => m.Qty < 0).ToList();
        var net = -taken.Sum(m => m.Qty);
        if (out_.Count == 0 || net + 0.000001m < request.Qty)
        {
            return SaleStockResult.Fail("stock.substitute", "That ingredient was not taken for this dish (or not that much).");
        }

        var substitute = await db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.ToProductId && p.IsActive && p.TrackStock, cancellationToken)
            .ConfigureAwait(false);
        if (substitute is null)
        {
            return SaleStockResult.Fail("stock.substitute", "The substitute must be a stock product.");
        }

        // Back at the cost it left with; the substitute leaves at its own average cost (same warehouse).
        var warehouse = out_[0].WarehouseId;
        var unitCost = out_.Sum(m => m.TotalCost) / out_.Sum(m => m.Qty);
        var posted = await stock.PostAsync(new StockPosting(MovementType.PosVoid, request.SourceType, request.SourceId, request.Date,
            [new StockLine(warehouse, request.FromProductId, request.Qty, Math.Round(unitCost, 6), request.SourceLineId)], request.NegativeApprovalId, "substitute"),
            cancellationToken).ConfigureAwait(false);
        if (!posted.Success)
        {
            return SaleStockResult.Fail(posted.ErrorCode ?? "stock.failed", posted.ErrorMessage ?? "Stock could not be updated.");
        }

        var taken2 = await stock.PostAsync(new StockPosting(MovementType.PosSale, request.SourceType, request.SourceId, request.Date,
            [new StockLine(warehouse, request.ToProductId, -request.Qty, null, request.SourceLineId)], request.NegativeApprovalId, "substitute"), cancellationToken)
            .ConfigureAwait(false);
        return taken2.Success
            ? new SaleStockResult(true, null, null, CostByLine(posted.Movements.Concat(taken2.Movements)))
            : SaleStockResult.Fail(taken2.ErrorCode ?? "stock.failed", taken2.ErrorMessage ?? "Stock could not be updated.");
    }

    /// <summary>Cost per source line, positive (outs are negative in the ledger).</summary>
    private static Dictionary<Guid, decimal> CostByLine(IEnumerable<StockMovement> movements, int sign = -1) =>
        movements.Where(m => m.SourceLineId != null).GroupBy(m => m.SourceLineId!.Value)
            .ToDictionary(g => g.Key, g => Math.Round(sign * g.Sum(m => m.TotalCost), 4));
}
