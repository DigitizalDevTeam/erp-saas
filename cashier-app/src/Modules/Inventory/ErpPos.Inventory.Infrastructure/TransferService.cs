using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.Platform.Data.Platform;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>
/// Transfers between warehouses (PRODUCTS-INVENTORY §3.5, fixes P4): draft → sent (out of the
/// source into the in-transit warehouse) → received (into the destination). Lots and serials
/// travel with the goods at their cost; what doesn't arrive is recorded as a transit loss.
/// </summary>
public sealed class TransferService(
    ErpPosDbContext db, StockService stock, UnitConverter units, IDocumentNumbering numbering, ICurrentActor actor, IClock clock,
    INotifier? notifier = null)
{
    public const string Source = "stock_transfer";

    public Task<InventoryResult> CreateAsync(CreateTransferRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        Guid? createdId = null;
        return RunThenNotifyAsync(async () =>
        {
            if (r.FromWarehouseId == r.ToWarehouseId)
            {
                return InventoryResult.Fail("transfer.same", "Choose two different warehouses.");
            }

            var warehouses = await db.Set<Warehouse>().Where(w => (w.Id == r.FromWarehouseId || w.Id == r.ToWarehouseId) && w.IsActive && !w.IsDeleted && w.Kind != WarehouseKind.Transit)
                .CountAsync(ct).ConfigureAwait(false);
            if (warehouses != 2)
            {
                return InventoryResult.Fail("document.warehouse", "Choose active warehouses.");
            }

            if (r.Lines.Count is 0 or > 500)
            {
                return InventoryResult.Fail("document.lines", "Add between 1 and 500 lines.");
            }

            var number = await numbering.NextAsync("stock_transfer", r.Date, null, ct).ConfigureAwait(false);
            var transfer = new StockTransfer(number, r.Date, r.FromWarehouseId, r.ToWarehouseId) { Note = Clean(r.Note) };
            db.Add(transfer);
            createdId = transfer.Id;
            foreach (var line in r.Lines)
            {
                var product = await db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == line.ProductId && !p.IsDeleted, ct).ConfigureAwait(false);
                if (product is null || !product.TrackStock || line.Qty <= 0)
                {
                    return InventoryResult.Fail("document.product", $"{product?.Name ?? "Product"}: needs stock and a quantity above zero.");
                }

                var baseQty = await units.ToBaseAsync(line.ProductId, line.UnitId, line.Qty, ct).ConfigureAwait(false);
                if (baseQty is null)
                {
                    return InventoryResult.Fail("document.unit", $"{product.Name}: this unit can't be converted to its stock unit.");
                }

                var hasVariants = await db.Set<Variant>().AnyAsync(v => v.ProductId == product.Id && !v.IsDeleted, ct).ConfigureAwait(false);
                if (hasVariants != (line.VariantId is not null))
                {
                    return InventoryResult.Fail("document.variant", $"{product.Name}: choose the variant.");
                }

                db.Add(new StockTransferLine(transfer.Id, line.ProductId, line.Qty, line.UnitId, baseQty.Value)
                {
                    VariantId = line.VariantId ?? Guid.Empty,
                    LotNo = Clean(line.LotNo)?.ToUpperInvariant(),
                    Serials = SerialText(line.Serials),
                });
            }

            if (r.SendNow || r.ReceiveNow)
            {
                var sent = await SendCoreAsync(transfer, ct).ConfigureAwait(false);
                if (!sent.Success)
                {
                    return sent;
                }

                if (r.ReceiveNow)
                {
                    var received = await ReceiveCoreAsync(transfer, new ReceiveTransferRequest([]), ct).ConfigureAwait(false);
                    if (!received.Success)
                    {
                        return received;
                    }
                }
            }

            return InventoryResult.Ok(transfer.Id);
        }, () => createdId, ct);
    }

    public Task<InventoryResult> SendAsync(Guid id, CancellationToken ct = default) => RunThenNotifyAsync(async () =>
    {
        var transfer = await db.Set<StockTransfer>().FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
        return transfer is not { Status: TransferStatus.Draft }
            ? InventoryResult.Fail("transfer.status", "Only a draft transfer can be sent.")
            : await SendCoreAsync(transfer, ct).ConfigureAwait(false);
    }, () => id, ct);

    public Task<InventoryResult> ReceiveAsync(Guid id, ReceiveTransferRequest r, CancellationToken ct = default) => InventoryTransaction.RunAsync(db, async () =>
    {
        var transfer = await db.Set<StockTransfer>().FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
        return transfer is not { Status: TransferStatus.Sent }
            ? InventoryResult.Fail("transfer.status", "Only a transfer in transit can be received.")
            : await ReceiveCoreAsync(transfer, r, ct).ConfigureAwait(false);
    }, ct);

    /// <summary>A draft is simply cancelled; a sent transfer goes back to the source (only if nothing was received).</summary>
    public Task<InventoryResult> CancelAsync(Guid id, CancellationToken ct = default) => InventoryTransaction.RunAsync(db, async () =>
    {
        var transfer = await db.Set<StockTransfer>().FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
        if (transfer is null || transfer.Status is TransferStatus.Received or TransferStatus.Cancelled)
        {
            return InventoryResult.Fail("transfer.status", "Only a draft or a transfer in transit can be cancelled.");
        }

        if (transfer.Status == TransferStatus.Sent)
        {
            var reversed = await stock.ReverseAsync(Source, transfer.Id, DateOnly.FromDateTime(clock.UtcNow.UtcDateTime), ct).ConfigureAwait(false);
            if (!reversed.Success)
            {
                return InventoryResult.Fail(reversed.ErrorCode!, reversed.ErrorMessage!);
            }
        }

        transfer.Status = TransferStatus.Cancelled;
        return InventoryResult.Ok(transfer.Id);
    }, ct);

    // ---- core -------------------------------------------------------------------------------

    private async Task<InventoryResult> SendCoreAsync(StockTransfer transfer, CancellationToken ct)
    {
        var lines = await LinesAsync(transfer.Id, ct).ConfigureAwait(false);
        var transit = await TransitAsync(ct).ConfigureAwait(false);
        var outs = lines.Select(l => new StockLine(transfer.FromWarehouseId, l.ProductId, -l.BaseQty, null, l.Id, l.LotNo, null, Split(l.Serials), l.VariantId)).ToList();
        var sent = await stock.PostAsync(new StockPosting(MovementType.TransferOut, Source, transfer.Id, transfer.Date, outs, Note: transfer.Number), ct).ConfigureAwait(false);
        if (!sent.Success)
        {
            return InventoryResult.Fail(sent.ErrorCode!, sent.ErrorMessage!);
        }

        // Into transit: exactly what left (same lots, serials and cost).
        var ins = await MirrorAsync(sent.Movements, transit, ct).ConfigureAwait(false);
        var inTransit = await stock.PostAsync(new StockPosting(MovementType.TransferIn, Source, transfer.Id, transfer.Date, ins, Note: transfer.Number), ct).ConfigureAwait(false);
        if (!inTransit.Success)
        {
            return InventoryResult.Fail(inTransit.ErrorCode!, inTransit.ErrorMessage!);
        }

        transfer.Status = TransferStatus.Sent;
        transfer.SentAtUtc = clock.UtcNow.UtcDateTime;
        transfer.SentBy = actor.UserId;
        return InventoryResult.Ok(transfer.Id);
    }

    private async Task<InventoryResult> ReceiveCoreAsync(StockTransfer transfer, ReceiveTransferRequest r, CancellationToken ct)
    {
        var lines = await LinesAsync(transfer.Id, ct).ConfigureAwait(false);
        var transit = await TransitAsync(ct).ConfigureAwait(false);
        var inTransit = (await db.Set<StockMovement>()
                .Where(m => m.SourceType == Source && m.SourceId == transfer.Id && m.WarehouseId == transit && m.Qty > 0 && m.ReversalOfId == null)
                .ToListAsync(ct).ConfigureAwait(false))
            .Concat(db.Set<StockMovement>().Local.Where(m => m.SourceType == Source && m.SourceId == transfer.Id && m.WarehouseId == transit && m.Qty > 0))
            .DistinctBy(m => m.Id).ToList();
        var serialValues = await SerialValuesAsync(inTransit, ct).ConfigureAwait(false);
        var lotNumbers = await LotNumbersAsync(inTransit, ct).ConfigureAwait(false);

        var arrived = new List<StockMovement>();
        var lost = new List<StockMovement>();
        foreach (var line in lines)
        {
            var request = r.Lines.FirstOrDefault(x => x.LineId == line.Id);
            var movements = inTransit.Where(m => m.SourceLineId == line.Id).ToList();
            var sent = movements.Sum(m => m.Qty);
            if (request is not null && (request.ReceivedQty < 0 || request.ReceivedQty > sent))
            {
                return InventoryResult.Fail("transfer.received_qty", "The quantity received must be between 0 and what was sent.");
            }

            var missingSerials = (request?.MissingSerials ?? []).Select(s => s.Trim().ToUpperInvariant()).ToHashSet();
            var toReceive = request?.ReceivedQty ?? sent;
            var received = 0m;
            foreach (var m in movements)
            {
                if (m.SerialId is { } sid)
                {
                    (missingSerials.Contains(serialValues[sid]) ? lost : arrived).Add(m);
                    received += missingSerials.Contains(serialValues[sid]) ? 0 : 1;
                    continue;
                }

                var take = Math.Min(m.Qty, toReceive - received);
                if (take > 0)
                {
                    arrived.Add(Part(m, take));
                    received += take;
                }

                if (m.Qty - take > 0)
                {
                    lost.Add(Part(m, m.Qty - take));
                }
            }

            line.ReceivedQty = received;
        }

        // Out of transit, into the destination (same lots, serials and cost); the rest is a transit loss.
        var takenOut = await stock.PostAsync(new StockPosting(MovementType.TransferOut, Source, transfer.Id, transfer.Date,
            arrived.Select(m => new StockLine(transit, m.ProductId, -m.Qty, null, m.SourceLineId, Lot(m, lotNumbers), null, Serial(m, serialValues), m.VariantId)).ToList(),
            Note: transfer.Number), ct).ConfigureAwait(false);
        if (!takenOut.Success)
        {
            return InventoryResult.Fail(takenOut.ErrorCode!, takenOut.ErrorMessage!);
        }

        var into = arrived.Select(m => new StockLine(transfer.ToWarehouseId, m.ProductId, m.Qty, m.UnitCost, m.SourceLineId, Lot(m, lotNumbers), null, Serial(m, serialValues), m.VariantId)).ToList();
        var posted = await stock.PostAsync(new StockPosting(MovementType.TransferIn, Source, transfer.Id, transfer.Date, into, Note: transfer.Number), ct).ConfigureAwait(false);
        if (!posted.Success)
        {
            return InventoryResult.Fail(posted.ErrorCode!, posted.ErrorMessage!);
        }

        if (lost.Count > 0)
        {
            var loss = await stock.PostAsync(new StockPosting(MovementType.Loss, Source, transfer.Id, transfer.Date,
                lost.Select(m => new StockLine(transit, m.ProductId, -m.Qty, null, m.SourceLineId, Lot(m, lotNumbers), null, Serial(m, serialValues), m.VariantId)).ToList(),
                Note: $"{transfer.Number}: not received"), ct).ConfigureAwait(false);
            if (!loss.Success)
            {
                return InventoryResult.Fail(loss.ErrorCode!, loss.ErrorMessage!);
            }
        }

        transfer.Status = TransferStatus.Received;
        transfer.ReceivedAtUtc = clock.UtcNow.UtcDateTime;
        transfer.ReceivedBy = actor.UserId;
        return InventoryResult.Ok(transfer.Id);
    }

    // ---- read -------------------------------------------------------------------------------

    public async Task<IReadOnlyList<TransferSummary>> ListAsync(IReadOnlyCollection<Guid> mine, IReadOnlyCollection<Guid> canReceive, CancellationToken ct = default)
    {
        var rows = await db.Set<StockTransfer>().AsNoTracking()
            .Where(t => mine.Contains(t.FromWarehouseId) || mine.Contains(t.ToWarehouseId))
            .OrderByDescending(t => t.Date).ThenByDescending(t => t.Number).Take(500).ToListAsync(ct).ConfigureAwait(false);
        var ids = rows.Select(t => t.Id).ToList();
        var counts = await db.Set<StockTransferLine>().Where(l => ids.Contains(l.TransferId)).GroupBy(l => l.TransferId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct).ConfigureAwait(false);
        var names = await db.Set<Warehouse>().AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Name, ct).ConfigureAwait(false);
        return rows.Select(t => Summary(t, names, counts.GetValueOrDefault(t.Id), canReceive)).ToList();
    }

    public async Task<TransferDto?> GetAsync(Guid id, IReadOnlyCollection<Guid> canReceive, CancellationToken ct = default)
    {
        var t = await db.Set<StockTransfer>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (t is null)
        {
            return null;
        }

        var lines = await db.Set<StockTransferLine>().AsNoTracking().Where(l => l.TransferId == id).ToListAsync(ct).ConfigureAwait(false);
        var productIds = lines.Select(l => l.ProductId).ToList();
        var products = await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        var symbols = await db.Set<Unit>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Symbol, ct).ConfigureAwait(false);
        var names = await db.Set<Warehouse>().AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Name, ct).ConfigureAwait(false);
        var variantIds = lines.Select(l => l.VariantId).Where(v => v != Guid.Empty).ToList();
        var variantLabels = await db.Set<Variant>().AsNoTracking().Where(v => variantIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct).ConfigureAwait(false);

        // Serials and lots actually sent (from the movements), so the receiver sees what to expect.
        var sentMovements = await db.Set<StockMovement>().AsNoTracking()
            .Where(m => m.SourceType == Source && m.SourceId == id && m.MovementType == MovementType.TransferOut && m.Qty < 0 && m.ReversalOfId == null && m.WarehouseId == t.FromWarehouseId)
            .ToListAsync(ct).ConfigureAwait(false);
        var serials = await SerialValuesAsync(sentMovements, ct).ConfigureAwait(false);
        var lots = await LotNumbersAsync(sentMovements, ct).ConfigureAwait(false);
        return new TransferDto(Summary(t, names, lines.Count, canReceive), lines.Select(l =>
        {
            var p = products.GetValueOrDefault(l.ProductId);
            var moved = sentMovements.Where(m => m.SourceLineId == l.Id).ToList();
            var lotText = string.Join(", ", moved.Where(m => m.LotId != Guid.Empty).Select(m => lots.GetValueOrDefault(m.LotId)).Distinct());
            var name = p?.Name ?? "?";
            if (variantLabels.TryGetValue(l.VariantId, out var label))
            {
                name += " · " + label;
            }

            return new TransferLineDto(l.Id, l.ProductId, name, p is null ? "?" : symbols.GetValueOrDefault(p.BaseUnitId) ?? "?", l.BaseQty, l.ReceivedQty,
                lotText.Length > 0 ? lotText : l.LotNo, moved.Where(m => m.SerialId is not null).Select(m => serials[m.SerialId!.Value]).ToList());
        }).ToList());
    }

    // ---- helpers ----------------------------------------------------------------------------

    /// <summary>Runs in a transaction; after it commits, receivers at the destination are told goods are on the way.</summary>
    private async Task<InventoryResult> RunThenNotifyAsync(Func<Task<InventoryResult>> work, Func<Guid?> transferId, CancellationToken ct)
    {
        var result = await InventoryTransaction.RunAsync(db, work, ct).ConfigureAwait(false);
        if (result.Success && notifier is not null && transferId() is { } id
            && await db.Set<StockTransfer>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false) is { Status: TransferStatus.Sent } sent)
        {
            var receivers = await db.Set<UserWarehouse>().Where(u => u.WarehouseId == sent.ToWarehouseId && u.CanReceive && !u.IsDeleted)
                .Select(u => u.UserId).ToListAsync(ct).ConfigureAwait(false);
            var to = await db.Set<Warehouse>().Where(w => w.Id == sent.ToWarehouseId).Select(w => w.Name).FirstAsync(ct).ConfigureAwait(false);
            await notifier.NotifyUsersAsync(receivers, new NotificationMessage("transfer.sent", "Notify_transfer_sent", $"{sent.Number} → {to}", "stock"), ct).ConfigureAwait(false);
        }

        return result;
    }

    private async Task<List<StockLine>> MirrorAsync(IReadOnlyList<StockMovement> outs, Guid toWarehouse, CancellationToken ct)
    {
        var serials = await SerialValuesAsync(outs, ct).ConfigureAwait(false);
        var lots = await LotNumbersAsync(outs, ct).ConfigureAwait(false);
        return outs.Select(m => new StockLine(toWarehouse, m.ProductId, -m.Qty, m.UnitCost, m.SourceLineId, Lot(m, lots), null, Serial(m, serials), m.VariantId)).ToList();
    }

    /// <summary>The transfer's lines, including ones added in this unit of work and not saved yet.</summary>
    private async Task<List<StockTransferLine>> LinesAsync(Guid transferId, CancellationToken ct) =>
        (await db.Set<StockTransferLine>().Where(l => l.TransferId == transferId).ToListAsync(ct).ConfigureAwait(false))
            .Concat(db.Set<StockTransferLine>().Local.Where(l => l.TransferId == transferId))
            .DistinctBy(l => l.Id).ToList();

    private async Task<Guid> TransitAsync(CancellationToken ct) =>
        await db.Set<Warehouse>().Where(w => w.Kind == WarehouseKind.Transit).Select(w => w.Id).FirstAsync(ct).ConfigureAwait(false);

    private async Task<Dictionary<Guid, string>> SerialValuesAsync(IEnumerable<StockMovement> movements, CancellationToken ct)
    {
        var ids = movements.Where(m => m.SerialId is not null).Select(m => m.SerialId!.Value).Distinct().ToList();
        var found = await db.Set<SerialUnit>().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Value, ct).ConfigureAwait(false);
        foreach (var local in db.Set<SerialUnit>().Local.Where(s => ids.Contains(s.Id)))
        {
            found[local.Id] = local.Value;
        }

        return found;
    }

    private async Task<Dictionary<Guid, string>> LotNumbersAsync(IEnumerable<StockMovement> movements, CancellationToken ct)
    {
        var ids = movements.Where(m => m.LotId != Guid.Empty).Select(m => m.LotId).Distinct().ToList();
        var found = await db.Set<Lot>().Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.LotNo, ct).ConfigureAwait(false);
        foreach (var local in db.Set<Lot>().Local.Where(l => ids.Contains(l.Id)))
        {
            found[local.Id] = local.LotNo;
        }

        return found;
    }

    /// <summary>A copy of a transit movement for part of its quantity (same product, lot, line and cost).</summary>
    private static StockMovement Part(StockMovement m, decimal qty) =>
        new(m.BusinessDate, m.PostedAtUtc, m.WarehouseId, m.ProductId, m.VariantId, m.LotId, qty, m.UnitCost, m.MovementType, m.SourceType, m.SourceId)
        {
            SourceLineId = m.SourceLineId,
        };

    private static string? Lot(StockMovement m, Dictionary<Guid, string> lots) => m.LotId == Guid.Empty ? null : lots.GetValueOrDefault(m.LotId);

    private static IReadOnlyList<string>? Serial(StockMovement m, Dictionary<Guid, string> serials) =>
        m.SerialId is { } sid && serials.TryGetValue(sid, out var value) ? [value] : null;

    private static TransferSummary Summary(StockTransfer t, Dictionary<Guid, string> names, int lines, IReadOnlyCollection<Guid> canReceive) =>
        new(t.Id, t.Number, t.Date, names.GetValueOrDefault(t.FromWarehouseId) ?? "?", names.GetValueOrDefault(t.ToWarehouseId) ?? "?", (int)t.Status, lines, t.Note,
            t.Status == TransferStatus.Sent && canReceive.Contains(t.ToWarehouseId), t.FromWarehouseId, t.ToWarehouseId);

    private static string[]? Split(string? serials) =>
        string.IsNullOrWhiteSpace(serials) ? null : serials.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? SerialText(IReadOnlyList<string>? serials) =>
        serials is null || serials.Count == 0 ? null : string.Join('\n', serials.Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0));
}
