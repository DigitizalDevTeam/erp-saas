using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>
/// Stock receipts (opening / receiving) and adjustments (loss, write-off, correction, internal use):
/// numbered documents posted through <see cref="StockService"/> in one transaction. Also the stock
/// list and the product ledger ("kardex").
/// </summary>
public sealed class StockDocumentService(ErpPosDbContext db, StockService stock, UnitConverter units, IDocumentNumbering numbering, ICurrentActor actor)
{
    public const string ReceiptSource = "stock_receipt";
    public const string AdjustmentSource = "stock_adjustment";
    private const int MaxLines = 500;

    // ---- receipts ---------------------------------------------------------------------------

    public Task<InventoryResult> CreateReceiptAsync(CreateReceiptRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        return InTransactionAsync(async () =>
        {
            if (!Enum.IsDefined(typeof(StockReceiptKind), r.Kind))
            {
                return InventoryResult.Fail("receipt.kind", "Choose opening stock or receipt.");
            }

            var check = await CheckDocumentAsync(r.WarehouseId, r.Lines, allowNegativeQty: false, ct).ConfigureAwait(false);
            if (check.Error is not null)
            {
                return check.Error;
            }

            var number = await numbering.NextAsync("stock_receipt", r.Date, null, ct).ConfigureAwait(false);
            var receipt = new StockReceipt(number, r.Date, r.WarehouseId, (StockReceiptKind)r.Kind) { Note = Clean(r.Note) };
            db.Add(receipt);
            var lines = new List<StockLine>();
            foreach (var (line, baseQty) in check.Lines)
            {
                var unitCost = line.UnitCost is { } c ? Math.Round(c * line.Qty / baseQty, Money.StoragePrecision) : (decimal?)null;
                var row = new StockReceiptLine(receipt.Id, line.ProductId, line.Qty, line.UnitId, baseQty, unitCost ?? 0)
                {
                    VariantId = line.VariantId ?? Guid.Empty,
                    LotNo = Clean(line.LotNo)?.ToUpperInvariant(),
                    ExpiryDate = line.ExpiryDate,
                    Serials = SerialText(line.Serials),
                };
                db.Add(row);
                lines.Add(new StockLine(r.WarehouseId, line.ProductId, baseQty, unitCost, row.Id, row.LotNo, line.ExpiryDate, line.Serials, line.VariantId ?? Guid.Empty));
            }

            var type = receipt.Kind == StockReceiptKind.Opening ? MovementType.Opening : MovementType.Receipt;
            var posted = await stock.PostAsync(new StockPosting(type, ReceiptSource, receipt.Id, r.Date, lines, Note: number), ct).ConfigureAwait(false);
            return posted.Success ? InventoryResult.Ok(receipt.Id) : InventoryResult.Fail(posted.ErrorCode!, posted.ErrorMessage!);
        }, ct);
    }

    // ---- adjustments ------------------------------------------------------------------------

    public Task<InventoryResult> CreateAdjustmentAsync(CreateAdjustmentRequest r, Guid? approvalId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        return InTransactionAsync(async () =>
        {
            if (!Enum.IsDefined(typeof(AdjustmentKind), r.Kind))
            {
                return InventoryResult.Fail("adjustment.kind", "Choose the kind of adjustment.");
            }

            if (string.IsNullOrWhiteSpace(r.Reason) || r.Reason.Trim().Length > 300)
            {
                return InventoryResult.Fail("adjustment.reason", "Enter the reason (up to 300 characters).");
            }

            var kind = (AdjustmentKind)r.Kind;
            var check = await CheckDocumentAsync(r.WarehouseId, r.Lines, allowNegativeQty: kind == AdjustmentKind.Correction, ct).ConfigureAwait(false);
            if (check.Error is not null)
            {
                return check.Error;
            }

            var number = await numbering.NextAsync("stock_adjustment", r.Date, null, ct).ConfigureAwait(false);
            var adjustment = new StockAdjustment(number, r.Date, r.WarehouseId, kind, r.Reason.Trim())
            {
                IssuedBy = actor.UserId,
                ApprovalId = approvalId,
                Witness = Clean(r.Witness),
            };
            db.Add(adjustment);

            // Losses, write-offs and internal use take stock out (entered as positive numbers);
            // a correction keeps its sign: + adds stock, − removes it.
            var rows = new List<StockAdjustmentLine>();
            var ins = new List<StockLine>();
            var outs = new List<StockLine>();
            foreach (var (line, baseQty) in check.Lines)
            {
                var outward = kind != AdjustmentKind.Correction || line.Qty < 0;
                var signedQty = outward ? -Math.Abs(line.Qty) : line.Qty;
                var signedBase = outward ? -Math.Abs(baseQty) : baseQty;
                var row = new StockAdjustmentLine(adjustment.Id, line.ProductId, signedQty, line.UnitId, signedBase)
                {
                    VariantId = line.VariantId ?? Guid.Empty,
                    LotNo = Clean(line.LotNo)?.ToUpperInvariant(),
                    Serials = SerialText(line.Serials),
                };
                db.Add(row);
                rows.Add(row);
                (outward ? outs : ins).Add(new StockLine(r.WarehouseId, line.ProductId, signedBase, line.UnitCost, row.Id, row.LotNo, line.ExpiryDate, line.Serials, line.VariantId ?? Guid.Empty));
            }

            var outType = kind switch
            {
                AdjustmentKind.Loss or AdjustmentKind.WriteOff => MovementType.Loss,
                AdjustmentKind.InternalUse => MovementType.InternalConsumption,
                _ => MovementType.AdjustmentOut,
            };
            var moved = new List<StockMovement>();
            foreach (var (type, list) in new[] { (MovementType.AdjustmentIn, ins), (outType, outs) })
            {
                if (list.Count == 0)
                {
                    continue;
                }

                var posted = await stock.PostAsync(new StockPosting(type, AdjustmentSource, adjustment.Id, r.Date, list, approvalId, number), ct).ConfigureAwait(false);
                if (!posted.Success)
                {
                    return InventoryResult.Fail(posted.ErrorCode!, posted.ErrorMessage!);
                }

                moved.AddRange(posted.Movements);
            }

            // Value each line at what it really moved (average cost at that moment), for loss reports.
            foreach (var row in rows)
            {
                row.TotalCost = moved.Where(m => m.SourceLineId == row.Id).Sum(m => m.TotalCost);
            }

            return InventoryResult.Ok(adjustment.Id);
        }, ct);
    }

    // ---- void -------------------------------------------------------------------------------

    public Task<InventoryResult> VoidAsync(string source, Guid id, CancellationToken ct = default) => InTransactionAsync(async () =>
    {
        DateOnly date;
        if (source == ReceiptSource)
        {
            var doc = await db.Set<StockReceipt>().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
            if (doc is null || doc.VoidedAtUtc is not null)
            {
                return InventoryResult.Fail("document.not_found", "Document not found or already voided.");
            }

            date = doc.Date;
            doc.VoidedAtUtc = DateTime.UtcNow;
        }
        else
        {
            var doc = await db.Set<StockAdjustment>().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
            if (doc is null || doc.VoidedAtUtc is not null)
            {
                return InventoryResult.Fail("document.not_found", "Document not found or already voided.");
            }

            date = doc.Date;
            doc.VoidedAtUtc = DateTime.UtcNow;
        }

        var reversed = await stock.ReverseAsync(source, id, date, ct).ConfigureAwait(false);
        return reversed.Success ? InventoryResult.Ok(id) : InventoryResult.Fail(reversed.ErrorCode!, reversed.ErrorMessage!);
    }, ct);

    // ---- lists ------------------------------------------------------------------------------

    public async Task<IReadOnlyList<StockDocSummary>> ListReceiptsAsync(IReadOnlyCollection<Guid> warehouses, CancellationToken ct = default)
    {
        var docs = await db.Set<StockReceipt>().AsNoTracking().Where(d => warehouses.Contains(d.WarehouseId))
            .OrderByDescending(d => d.Date).ThenByDescending(d => d.Number).Take(500).ToListAsync(ct).ConfigureAwait(false);
        var ids = docs.Select(d => d.Id).ToList();
        var lines = await db.Set<StockReceiptLine>().AsNoTracking().Where(l => ids.Contains(l.ReceiptId))
            .GroupBy(l => l.ReceiptId).Select(g => new { g.Key, Count = g.Count(), Value = g.Sum(l => l.BaseQty * l.UnitCost) })
            .ToDictionaryAsync(x => x.Key, ct).ConfigureAwait(false);
        var names = await WarehouseNamesAsync(ct).ConfigureAwait(false);
        return docs.Select(d => new StockDocSummary(d.Id, d.Number, d.Date, names.GetValueOrDefault(d.WarehouseId) ?? "?", (int)d.Kind,
            lines.GetValueOrDefault(d.Id)?.Count ?? 0, Math.Round(lines.GetValueOrDefault(d.Id)?.Value ?? 0, 2), d.Note, d.VoidedAtUtc is not null, null)).ToList();
    }

    public async Task<IReadOnlyList<StockDocSummary>> ListAdjustmentsAsync(IReadOnlyCollection<Guid> warehouses, CancellationToken ct = default)
    {
        var docs = await db.Set<StockAdjustment>().AsNoTracking().Where(d => warehouses.Contains(d.WarehouseId))
            .OrderByDescending(d => d.Date).ThenByDescending(d => d.Number).Take(500).ToListAsync(ct).ConfigureAwait(false);
        var ids = docs.Select(d => d.Id).ToList();
        var lines = await db.Set<StockAdjustmentLine>().AsNoTracking().Where(l => ids.Contains(l.AdjustmentId))
            .GroupBy(l => l.AdjustmentId).Select(g => new { g.Key, Count = g.Count(), Value = g.Sum(l => l.TotalCost) })
            .ToDictionaryAsync(x => x.Key, ct).ConfigureAwait(false);
        var names = await WarehouseNamesAsync(ct).ConfigureAwait(false);
        return docs.Select(d => new StockDocSummary(d.Id, d.Number, d.Date, names.GetValueOrDefault(d.WarehouseId) ?? "?", (int)d.Kind,
            lines.GetValueOrDefault(d.Id)?.Count ?? 0, Math.Round(lines.GetValueOrDefault(d.Id)?.Value ?? 0, 2), d.Reason, d.VoidedAtUtc is not null, null)).ToList();
    }

    /// <summary>Stock on hand per warehouse and product, valued at the moving average.</summary>
    public async Task<IReadOnlyList<StockRow>> StockAsync(IReadOnlyCollection<Guid> warehouses, string? search, bool onlyWithStock, CancellationToken ct = default)
    {
        var costs = db.Set<StockCost>().AsNoTracking().Where(c => warehouses.Contains(c.WarehouseId));
        if (onlyWithStock)
        {
            costs = costs.Where(c => c.QtyOnHand != 0);
        }

        var rows = await costs.ToListAsync(ct).ConfigureAwait(false);
        var productIds = rows.Select(r => r.ProductId).Distinct().ToList();
        var products = await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            rows = rows.Where(r => products.TryGetValue(r.ProductId, out var p)
                && (p.Name.Contains(s, StringComparison.OrdinalIgnoreCase) || p.Code.Contains(s, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        var unitSymbols = await db.Set<Unit>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Symbol, ct).ConfigureAwait(false);
        var variantLabels = await db.Set<Variant>().AsNoTracking().Where(v => productIds.Contains(v.ProductId)).ToDictionaryAsync(v => v.Id, v => v.Label, ct).ConfigureAwait(false);
        var names = await WarehouseNamesAsync(ct).ConfigureAwait(false);
        var lotBalances = await db.Set<StockBalance>().AsNoTracking()
            .Where(b => warehouses.Contains(b.WarehouseId) && productIds.Contains(b.ProductId) && b.LotId != Guid.Empty && b.QtyOnHand > 0)
            .ToListAsync(ct).ConfigureAwait(false);
        var lots = await db.Set<Lot>().AsNoTracking().Where(l => lotBalances.Select(b => b.LotId).Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct).ConfigureAwait(false);

        return rows.Where(r => products.ContainsKey(r.ProductId)).Select(r =>
        {
            var p = products[r.ProductId];
            var myLots = lotBalances.Where(b => b.WarehouseId == r.WarehouseId && b.ProductId == r.ProductId && b.VariantId == r.VariantId).ToList();
            var nextExpiry = myLots.Select(b => lots.GetValueOrDefault(b.LotId)?.ExpiryDate).Where(e => e is not null).Min();
            return new StockRow(r.WarehouseId, names.GetValueOrDefault(r.WarehouseId) ?? "?", p.Id, p.Code, p.Name, unitSymbols.GetValueOrDefault(p.BaseUnitId) ?? "?",
                r.QtyOnHand, r.AvgCost, Math.Round(r.QtyOnHand * r.AvgCost, 2), (int)p.Tracking, myLots.Count, nextExpiry,
                r.VariantId == Guid.Empty ? null : r.VariantId, r.VariantId == Guid.Empty ? null : variantLabels.GetValueOrDefault(r.VariantId));
        }).OrderBy(r => r.Product, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Warehouse, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<IReadOnlyList<LotStockDto>> LotsAsync(Guid productId, Guid warehouseId, CancellationToken ct = default)
    {
        var balances = await db.Set<StockBalance>().AsNoTracking()
            .Where(b => b.ProductId == productId && b.WarehouseId == warehouseId && b.LotId != Guid.Empty && b.QtyOnHand > 0).ToListAsync(ct).ConfigureAwait(false);
        var lots = await db.Set<Lot>().AsNoTracking().Where(l => balances.Select(b => b.LotId).Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct).ConfigureAwait(false);
        return balances.Where(b => lots.ContainsKey(b.LotId))
            .Select(b => new LotStockDto(b.LotId, lots[b.LotId].LotNo, lots[b.LotId].ExpiryDate, b.QtyOnHand))
            .OrderBy(l => l.ExpiryDate ?? DateOnly.MaxValue).ToList();
    }

    public async Task<IReadOnlyList<string>> SerialsAsync(Guid productId, Guid warehouseId, CancellationToken ct = default) =>
        await db.Set<SerialUnit>().AsNoTracking().Where(s => s.ProductId == productId && s.WarehouseId == warehouseId && s.Status == SerialStatus.InStock)
            .OrderBy(s => s.Value).Select(s => s.Value).ToListAsync(ct).ConfigureAwait(false);

    /// <summary>The product's ledger with a running balance (per warehouse when one is chosen).</summary>
    public async Task<IReadOnlyList<MovementDto>> MovementsAsync(Guid productId, IReadOnlyCollection<Guid> warehouses, DateOnly? from, DateOnly? to,
        Func<IReadOnlyCollection<Guid>, Task<IReadOnlyDictionary<Guid, string>>> userNames, CancellationToken ct = default)
    {
        var all = await db.Set<StockMovement>().AsNoTracking().Where(m => m.ProductId == productId && warehouses.Contains(m.WarehouseId))
            .OrderBy(m => m.PostedAtUtc).ThenBy(m => m.Id).ToListAsync(ct).ConfigureAwait(false);
        var names = await WarehouseNamesAsync(ct).ConfigureAwait(false);
        var lotIds = all.Where(m => m.LotId != Guid.Empty).Select(m => m.LotId).Distinct().ToList();
        var lots = await db.Set<Lot>().AsNoTracking().Where(l => lotIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.LotNo, ct).ConfigureAwait(false);
        var serialIds = all.Where(m => m.SerialId != null).Select(m => m.SerialId!.Value).Distinct().ToList();
        var serials = await db.Set<SerialUnit>().AsNoTracking().Where(s => serialIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Value, ct).ConfigureAwait(false);
        var users = await userNames(all.Where(m => m.UserId != null).Select(m => m.UserId!.Value).Distinct().ToList()).ConfigureAwait(false);
        var receiptNos = await db.Set<StockReceipt>().AsNoTracking().Select(d => new { d.Id, d.Number }).ToDictionaryAsync(d => d.Id, d => d.Number, ct).ConfigureAwait(false);
        var adjustmentNos = await db.Set<StockAdjustment>().AsNoTracking().Select(d => new { d.Id, d.Number }).ToDictionaryAsync(d => d.Id, d => d.Number, ct).ConfigureAwait(false);

        var running = 0m;
        var result = new List<MovementDto>();
        foreach (var m in all)
        {
            running += m.Qty;
            if ((from is { } f && m.BusinessDate < f) || (to is { } t && m.BusinessDate > t))
            {
                continue;
            }

            var number = receiptNos.GetValueOrDefault(m.SourceId) ?? adjustmentNos.GetValueOrDefault(m.SourceId);
            result.Add(new MovementDto(m.Id, m.BusinessDate, m.PostedAtUtc, names.GetValueOrDefault(m.WarehouseId) ?? "?", (int)m.MovementType, m.SourceType, m.SourceId,
                number, lots.GetValueOrDefault(m.LotId), m.SerialId is { } sid ? serials.GetValueOrDefault(sid) : null, m.Qty, m.UnitCost, running,
                m.ReversalOfId is not null, m.UserId is { } u && users.TryGetValue(u, out var n) ? n : null));
        }

        result.Reverse(); // newest first on screen
        return result;
    }

    // ---- helpers ----------------------------------------------------------------------------

    private sealed record CheckedDocument(InventoryResult? Error, List<(StockDocLine Line, decimal BaseQty)> Lines);

    private async Task<CheckedDocument> CheckDocumentAsync(Guid warehouseId, IReadOnlyList<StockDocLine> lines, bool allowNegativeQty, CancellationToken ct)
    {
        var warehouse = await db.Set<Warehouse>().AsNoTracking().FirstOrDefaultAsync(w => w.Id == warehouseId && !w.IsDeleted, ct).ConfigureAwait(false);
        if (warehouse is null || !warehouse.IsActive || warehouse.Kind == WarehouseKind.Transit)
        {
            return new(InventoryResult.Fail("document.warehouse", "Choose an active warehouse."), []);
        }

        if (lines.Count is 0 or > MaxLines)
        {
            return new(InventoryResult.Fail("document.lines", $"Add between 1 and {MaxLines} lines."), []);
        }

        var result = new List<(StockDocLine, decimal)>();
        foreach (var line in lines)
        {
            if (line.Qty == 0 || (!allowNegativeQty && line.Qty < 0) || line.UnitCost is < 0)
            {
                return new(InventoryResult.Fail("document.qty", "Quantities must be above zero (and costs not negative)."), []);
            }

            var product = await db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == line.ProductId && !p.IsDeleted, ct).ConfigureAwait(false);
            if (product is null || !product.TrackStock)
            {
                return new(InventoryResult.Fail("document.product", $"{product?.Name ?? "Product"} doesn't keep stock."), []);
            }

            // Products with variants keep stock per variant: the line must say which one.
            var variantError = await CheckVariantAsync(product, line.VariantId, ct).ConfigureAwait(false);
            if (variantError is not null)
            {
                return new(variantError, []);
            }

            var baseQty = await units.ToBaseAsync(line.ProductId, line.UnitId, line.Qty, ct).ConfigureAwait(false);
            if (baseQty is null)
            {
                return new(InventoryResult.Fail("document.unit", $"{product.Name}: this unit can't be converted to its stock unit."), []);
            }

            result.Add((line, baseQty.Value));
        }

        return new(null, result);
    }

    private Task<InventoryResult> InTransactionAsync(Func<Task<InventoryResult>> work, CancellationToken ct) => InventoryTransaction.RunAsync(db, work, ct);

    private async Task<Dictionary<Guid, string>> WarehouseNamesAsync(CancellationToken ct) =>
        await db.Set<Warehouse>().AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Name, ct).ConfigureAwait(false);

    /// <summary>A product with variants needs one of its variants on every stock line; others need none.</summary>
    internal async Task<InventoryResult?> CheckVariantAsync(Product product, Guid? variantId, CancellationToken ct)
    {
        var hasVariants = await db.Set<Variant>().AnyAsync(v => v.ProductId == product.Id && !v.IsDeleted, ct).ConfigureAwait(false);
        if (hasVariants && variantId is null)
        {
            return InventoryResult.Fail("document.variant", $"{product.Name}: choose the variant.");
        }

        if (variantId is { } v && !await db.Set<Variant>().AnyAsync(x => x.Id == v && x.ProductId == product.Id, ct).ConfigureAwait(false))
        {
            return InventoryResult.Fail("document.variant", $"{product.Name}: unknown variant.");
        }

        return null;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? SerialText(IReadOnlyList<string>? serials) =>
        serials is null || serials.Count == 0 ? null : string.Join('\n', serials.Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0));
}
