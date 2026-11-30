using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>
/// Buffet events (erp-saas Buffet Events). Draft → Prepared → Completed (or Cancelled from a draft).
/// Prepare makes each recipe line through a production order (ingredients out, the preparation into stock);
/// lines without a recipe are served from stock as they are. Close records used / leftover / waste per line:
/// used leaves stock as the buffet's cost of sales, waste as a kitchen loss, leftovers stay for the next day.
/// The charge itself is per cover, at the POS; nothing here touches a sale.
/// </summary>
public sealed class BuffetService(ErpPosDbContext db, StockService stock, ProductionService production, IDocumentNumbering numbering, IClock clock)
{
    public const string Source = "kit_buffet";
    public const string Series = "buffet_event";

    public async Task<IReadOnlyList<BuffetDto>> ListAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var events = await db.Set<BuffetEvent>().AsNoTracking().Where(e => e.Date >= from && e.Date <= to).OrderByDescending(e => e.Date)
            .ToListAsync(ct).ConfigureAwait(false);
        var list = new List<BuffetDto>();
        foreach (var e in events)
        {
            list.Add(await DtoAsync(e, ct).ConfigureAwait(false));
        }

        return list;
    }

    public async Task<BuffetDto?> GetAsync(Guid id, CancellationToken ct = default) =>
        await db.Set<BuffetEvent>().AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct).ConfigureAwait(false) is { } e ? await DtoAsync(e, ct).ConfigureAwait(false) : null;

    /// <summary>New draft (id null) or a draft changed.</summary>
    public Task<InventoryResult> SaveAsync(Guid? id, SaveBuffetRequest r, CancellationToken ct = default) => InventoryTransaction.RunAsync(db, async () =>
    {
        if (r.Covers <= 0 || r.Lines.Count == 0)
        {
            return InventoryResult.Fail("buffet.values", "Enter the expected covers and at least one item.");
        }

        if (!await db.Set<Warehouse>().AnyAsync(w => w.Id == r.WarehouseId, ct).ConfigureAwait(false))
        {
            return InventoryResult.Fail("buffet.warehouse", "Choose the kitchen store.");
        }

        var ids = r.Lines.Select(l => l.ProductId).Distinct().ToList();
        if (await db.Set<Product>().CountAsync(p => ids.Contains(p.Id) && p.TrackStock, ct).ConfigureAwait(false) != ids.Count)
        {
            return InventoryResult.Fail("buffet.items", "Each buffet item must be a stock product.");
        }

        BuffetEvent e;
        if (id is { } existing)
        {
            e = (await db.Set<BuffetEvent>().FirstOrDefaultAsync(x => x.Id == existing, ct).ConfigureAwait(false))!;
            if (e is not { Status: BuffetStatus.Draft })
            {
                return InventoryResult.Fail("buffet.state", "Only a draft can be changed.");
            }

            db.RemoveRange(await db.Set<BuffetLine>().Where(l => l.EventId == e.Id).ToListAsync(ct).ConfigureAwait(false));
        }
        else
        {
            e = new BuffetEvent(await numbering.NextAsync(Series, r.Date, null, ct).ConfigureAwait(false), r.Date, r.WarehouseId);
            db.Add(e);
        }

        (e.Date, e.MealService, e.WarehouseId, e.Covers, e.PricePerCover, e.Note) =
            (r.Date, Clean(r.MealService), r.WarehouseId, r.Covers, Math.Max(0, r.PricePerCover), Clean(r.Note));
        var sort = 0;
        foreach (var l in r.Lines)
        {
            var planned = l.PerCover > 0 ? Math.Round(l.PerCover * r.Covers, 3) : l.Qty;
            if (planned <= 0)
            {
                continue;
            }

            db.Add(new BuffetLine(e.Id, l.ProductId) { PerCover = Math.Max(0, l.PerCover), PlannedQty = planned, Sort = sort++ });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(e.Id);
    }, ct);

    /// <summary>
    /// Makes the food: a production order per recipe line (started and completed for the planned quantity).
    /// Line by line, so after a shortage the chef fixes stock and prepares again; prepared lines are not made twice.
    /// </summary>
    public async Task<InventoryResult> PrepareAsync(Guid id, CancellationToken ct = default)
    {
        var e = await db.Set<BuffetEvent>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (e is not { Status: BuffetStatus.Draft })
        {
            return InventoryResult.Fail("buffet.state", "Only a draft can be prepared.");
        }

        var lines = await db.Set<BuffetLine>().Where(l => l.EventId == id && !l.IsPrepared).OrderBy(l => l.Sort).ToListAsync(ct).ConfigureAwait(false);
        var withRecipe = (await db.Set<Recipe>().AsNoTracking().Where(r => r.Status == RecipeStatus.Approved && r.VariantId == Guid.Empty)
            .Select(r => r.ProductId).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
        foreach (var line in lines)
        {
            if (withRecipe.Contains(line.ProductId))
            {
                var made = line.ProductionOrderId is { } existing ? InventoryResult.Ok(existing)
                    : await production.CreateAsync(new CreateProductionOrderRequest(line.ProductId, null, line.PlannedQty, e.WarehouseId, e.Date, e.Number), ct).ConfigureAwait(false);
                if (!made.Success)
                {
                    return made;
                }

                line.ProductionOrderId = made.Id;
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                var order = await db.Set<ProductionOrder>().AsNoTracking().FirstAsync(o => o.Id == made.Id, ct).ConfigureAwait(false);
                if (order.Status == ProductionStatus.Planned && await production.StartAsync(order.Id, ct).ConfigureAwait(false) is { Success: false } started)
                {
                    return started;
                }

                if (await production.CompleteAsync(order.Id, new CompleteProductionRequest(line.PlannedQty, e.Number, e.Date.AddDays(1)), ct).ConfigureAwait(false)
                    is { Success: false } completed)
                {
                    return completed;
                }
            }

            line.IsPrepared = true;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        (e.Status, e.PreparedAtUtc) = (BuffetStatus.Prepared, clock.UtcNow.UtcDateTime);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(id);
    }

    /// <summary>After service: used + leftover + waste must equal what was prepared, line by line.</summary>
    public Task<InventoryResult> CloseAsync(Guid id, CloseBuffetRequest r, CancellationToken ct = default) => InventoryTransaction.RunAsync(db, async () =>
    {
        var e = await db.Set<BuffetEvent>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (e is not { Status: BuffetStatus.Prepared })
        {
            return InventoryResult.Fail("buffet.state", "Only a prepared buffet can be closed.");
        }

        var lines = await db.Set<BuffetLine>().Where(l => l.EventId == id).ToListAsync(ct).ConfigureAwait(false);
        var given = r.Lines.ToDictionary(l => l.LineId);
        var names = await db.Set<Product>().AsNoTracking().Where(p => lines.Select(l => l.ProductId).Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct).ConfigureAwait(false);
        foreach (var line in lines)
        {
            if (!given.TryGetValue(line.Id, out var g) || g.Used < 0 || g.Leftover < 0 || g.Waste < 0 || Math.Abs(g.Used + g.Leftover + g.Waste - line.PlannedQty) > 0.0005m)
            {
                return InventoryResult.Fail("buffet.reconcile",
                    $"{names.GetValueOrDefault(line.ProductId)}: used + leftover + waste must equal what was prepared ({line.PlannedQty:0.###}).");
            }

            (line.UsedQty, line.LeftoverQty, line.WasteQty) = (g.Used, g.Leftover, g.Waste);
        }

        // Used = the buffet's cost of sales; waste = a kitchen loss; leftovers stay in stock.
        foreach (var (type, pick) in new (MovementType, Func<BuffetLine, decimal>)[] { (MovementType.Sale, l => l.UsedQty), (MovementType.KitchenLoss, l => l.WasteQty) })
        {
            var stockLines = lines.Where(l => pick(l) > 0).Select(l => new StockLine(e.WarehouseId, l.ProductId, -pick(l))).ToList();
            if (stockLines.Count == 0)
            {
                continue;
            }

            var posted = await stock.PostAsync(new StockPosting(type, Source, e.Id, e.Date, stockLines, Note: e.Number), ct).ConfigureAwait(false);
            if (!posted.Success)
            {
                return InventoryResult.Fail(posted.ErrorCode!, posted.ErrorMessage!);
            }
        }

        (e.Status, e.FoodSafetyNote, e.ClosedAtUtc) = (BuffetStatus.Completed, Clean(r.FoodSafetyNote), clock.UtcNow.UtcDateTime);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(id);
    }, ct);

    /// <summary>Only a draft can be cancelled; a prepared buffet is closed (reconciled) instead.</summary>
    public async Task<InventoryResult> CancelAsync(Guid id, CancellationToken ct = default)
    {
        var e = await db.Set<BuffetEvent>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (e is not { Status: BuffetStatus.Draft })
        {
            return InventoryResult.Fail("buffet.state", "Only a draft can be cancelled; close a prepared buffet instead.");
        }

        e.Status = BuffetStatus.Cancelled;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(id);
    }

    private async Task<BuffetDto> DtoAsync(BuffetEvent e, CancellationToken ct)
    {
        var lines = await db.Set<BuffetLine>().AsNoTracking().Where(l => l.EventId == e.Id).OrderBy(l => l.Sort).ToListAsync(ct).ConfigureAwait(false);
        var ids = lines.Select(l => l.ProductId).ToList();
        var products = await db.Set<Product>().AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        var units = await db.Set<Unit>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Symbol, ct).ConfigureAwait(false);
        var withRecipe = (await db.Set<Recipe>().AsNoTracking().Where(r => ids.Contains(r.ProductId) && r.Status == RecipeStatus.Approved && r.VariantId == Guid.Empty)
            .Select(r => r.ProductId).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
        var warehouse = await db.Set<Warehouse>().AsNoTracking().Where(w => w.Id == e.WarehouseId).Select(w => w.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? "?";
        return new BuffetDto(e.Id, e.Number, e.Date, e.MealService, e.WarehouseId, warehouse, e.Covers, e.PricePerCover, (int)e.Status, e.Note, e.FoodSafetyNote,
            lines.Select(l =>
            {
                var p = products.GetValueOrDefault(l.ProductId);
                return new BuffetLineDto(l.Id, l.ProductId, p?.Name ?? "?", p is null ? "" : units.GetValueOrDefault(p.BaseUnitId) ?? "", l.PerCover, l.PlannedQty,
                    l.ProductionOrderId is not null || withRecipe.Contains(l.ProductId), l.IsPrepared, l.UsedQty, l.LeftoverQty, l.WasteQty);
            }).ToList());
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
