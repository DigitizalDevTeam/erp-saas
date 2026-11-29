using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>
/// Kitchen production (PHASE-05 module 12) on the one recipe model: production orders scale the
/// approved recipe to the quantity wanted (with each line's loss %), take the ingredients when
/// started and bring the prepared item in at their cost when completed (yield variance shows as the
/// difference). Production plans turn expected guests into orders. Stock moves post to the books
/// through the posting hook (production consume / output).
/// </summary>
public sealed class ProductionService(ErpPosDbContext db, StockService stock, IStockGateway gateway, ConsumptionResolver resolver, UnitConverter units,
    IDocumentNumbering numbering, IClock clock, IDocumentBrandingSource branding)
{
    public const string Source = "kit_prod";
    public const string Series = "production_order";

    private DateOnly Today => DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

    // ---- orders ------------------------------------------------------------------------------

    public async Task<InventoryResult> CreateAsync(CreateProductionOrderRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Qty <= 0)
        {
            return InventoryResult.Fail("production.qty", "Enter how much to make.");
        }

        var product = await db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == r.ProductId && p.IsActive, ct).ConfigureAwait(false);
        if (product is not { TrackStock: true })
        {
            return InventoryResult.Fail("production.product", "Choose an active item that keeps stock (a prepared item).");
        }

        var recipe = await resolver.ApprovedRecipeAsync(product.Id, r.VariantId ?? Guid.Empty, ct).ConfigureAwait(false);
        if (recipe is null)
        {
            return InventoryResult.Fail("production.recipe", "The item has no approved recipe.");
        }

        if (!await db.Set<Warehouse>().AnyAsync(w => w.Id == r.WarehouseId && w.IsActive, ct).ConfigureAwait(false))
        {
            return InventoryResult.Fail("production.warehouse", "Choose the kitchen warehouse.");
        }

        var date = r.Date ?? Today;
        var order = new ProductionOrder(await numbering.NextAsync(Series, date, null, ct).ConfigureAwait(false), product.Id, r.VariantId ?? Guid.Empty, r.Qty,
            r.WarehouseId, date) { RecipeId = recipe.Id, Note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim() };
        db.Add(order);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(order.Id);
    }

    /// <summary>The ingredients an order needs: recipe lines × (qty ÷ yield) × (1 + loss %), in each ingredient's base unit.</summary>
    private async Task<List<(Guid ProductId, Guid VariantId, decimal Qty)>> IngredientsAsync(ProductionOrder order, CancellationToken ct)
    {
        var recipe = await db.Set<Recipe>().AsNoTracking().FirstAsync(x => x.Id == order.RecipeId, ct).ConfigureAwait(false);
        var yieldBase = await units.ToBaseAsync(order.ProductId, recipe.YieldUnitId, recipe.YieldQty, ct).ConfigureAwait(false) ?? recipe.YieldQty;
        var factor = yieldBase == 0 ? 0 : order.PlannedQty / yieldBase;
        var list = new List<(Guid, Guid, decimal)>();
        foreach (var l in await db.Set<RecipeLine>().AsNoTracking().Where(x => x.RecipeId == recipe.Id).OrderBy(x => x.Sort).ToListAsync(ct).ConfigureAwait(false))
        {
            var perYield = await units.ToBaseAsync(l.IngredientProductId, l.UnitId, l.Qty, ct).ConfigureAwait(false) ?? l.Qty;
            list.Add((l.IngredientProductId, l.IngredientVariantId, Math.Round(perYield * (1 + (l.LossPct / 100)) * factor, 6)));
        }

        return list;
    }

    public Task<InventoryResult> StartAsync(Guid id, CancellationToken ct = default) => InventoryTransaction.RunAsync(db, async () =>
    {
        var order = await db.Set<ProductionOrder>().FirstOrDefaultAsync(o => o.Id == id, ct).ConfigureAwait(false);
        if (order is not { Status: ProductionStatus.Planned })
        {
            return InventoryResult.Fail("production.state", "Only a planned order can be started.");
        }

        var ingredients = await IngredientsAsync(order, ct).ConfigureAwait(false);
        var posted = await stock.PostAsync(new StockPosting(MovementType.ProductionConsume, Source, order.Id, Today,
            ingredients.Where(i => i.Qty > 0).Select(i => new StockLine(order.WarehouseId, i.ProductId, -i.Qty, null, null, null, null, null, i.VariantId)).ToList(),
            Note: order.Number), ct).ConfigureAwait(false);
        if (!posted.Success)
        {
            return InventoryResult.Fail(posted.ErrorCode!, posted.ErrorMessage!);
        }

        (order.Status, order.StartedAtUtc, order.IngredientCost) = (ProductionStatus.Started, clock.UtcNow.UtcDateTime, -posted.Movements.Sum(m => m.TotalCost));
        return InventoryResult.Ok(order.Id);
    }, ct);

    /// <summary>The prepared item comes in at the cost of the ingredients used; a different quantity than planned is the yield variance.</summary>
    public Task<InventoryResult> CompleteAsync(Guid id, CompleteProductionRequest r, CancellationToken ct = default) => InventoryTransaction.RunAsync(db, async () =>
    {
        ArgumentNullException.ThrowIfNull(r);
        var order = await db.Set<ProductionOrder>().FirstOrDefaultAsync(o => o.Id == id, ct).ConfigureAwait(false);
        if (order is not { Status: ProductionStatus.Started })
        {
            return InventoryResult.Fail("production.state", "Start the order first.");
        }

        if (r.ProducedQty <= 0)
        {
            return InventoryResult.Fail("production.qty", "Enter how much was made.");
        }

        var unitCost = Math.Round(order.IngredientCost / r.ProducedQty, Money.StoragePrecision);
        var lot = string.IsNullOrWhiteSpace(r.LotNo) ? order.Number : r.LotNo.Trim().ToUpperInvariant();
        var posted = await stock.PostAsync(new StockPosting(MovementType.ProductionOutput, Source, order.Id, Today,
            [new StockLine(order.WarehouseId, order.ProductId, r.ProducedQty, unitCost, null, lot, r.ExpiryDate, null, order.VariantId)], Note: order.Number), ct)
            .ConfigureAwait(false);
        if (!posted.Success)
        {
            return InventoryResult.Fail(posted.ErrorCode!, posted.ErrorMessage!);
        }

        if (posted.Movements.Count == 1)
        {
            posted.Movements[0].SetExactTotal(order.IngredientCost);
        }

        (order.Status, order.ProducedQty, order.LotNo, order.ExpiryDate, order.CompletedAtUtc) =
            (ProductionStatus.Completed, r.ProducedQty, lot, r.ExpiryDate, clock.UtcNow.UtcDateTime);
        return InventoryResult.Ok(order.Id);
    }, ct);

    /// <summary>Cancels an order; a started one gives its ingredients back (same lots and cost).</summary>
    public Task<InventoryResult> CancelAsync(Guid id, CancellationToken ct = default) => InventoryTransaction.RunAsync(db, async () =>
    {
        var order = await db.Set<ProductionOrder>().FirstOrDefaultAsync(o => o.Id == id, ct).ConfigureAwait(false);
        if (order is not { Status: ProductionStatus.Planned or ProductionStatus.Started })
        {
            return InventoryResult.Fail("production.state", "A completed or cancelled order can't be cancelled.");
        }

        if (order.Status == ProductionStatus.Started && await gateway.ReverseAsync(Source, order.Id, Today, ct).ConfigureAwait(false) is { Success: false } back)
        {
            return InventoryResult.Fail(back.ErrorCode ?? "stock.failed", back.ErrorMessage ?? "The ingredients could not be returned.");
        }

        order.Status = ProductionStatus.Cancelled;
        return InventoryResult.Ok(order.Id);
    }, ct);

    public async Task<IReadOnlyList<ProductionOrderDto>> ListAsync(DateOnly from, DateOnly to, int? status, CancellationToken ct = default)
    {
        var orders = await db.Set<ProductionOrder>().AsNoTracking().Where(o => o.Date >= from && o.Date <= to && (status == null || (int)o.Status == status))
            .OrderByDescending(o => o.Date).ThenByDescending(o => o.CreatedAtUtc).Take(500).ToListAsync(ct).ConfigureAwait(false);
        var result = new List<ProductionOrderDto>();
        foreach (var o in orders)
        {
            result.Add(await DtoAsync(o, withIngredients: false, ct).ConfigureAwait(false));
        }

        return result;
    }

    public async Task<ProductionOrderDto?> GetAsync(Guid id, CancellationToken ct = default) =>
        await db.Set<ProductionOrder>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct).ConfigureAwait(false) is { } o
            ? await DtoAsync(o, withIngredients: true, ct).ConfigureAwait(false)
            : null;

    private async Task<ProductionOrderDto> DtoAsync(ProductionOrder o, bool withIngredients, CancellationToken ct)
    {
        var product = await db.Set<Product>().AsNoTracking().FirstAsync(p => p.Id == o.ProductId, ct).ConfigureAwait(false);
        var unit = await db.Set<Unit>().AsNoTracking().Where(u => u.Id == product.BaseUnitId).Select(u => u.Symbol).FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? "";
        var warehouse = await db.Set<Warehouse>().AsNoTracking().Where(w => w.Id == o.WarehouseId).Select(w => w.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? "?";
        var ingredients = new List<ProductionIngredientDto>();
        if (withIngredients && o.RecipeId is not null)
        {
            foreach (var (pid, variant, qty) in await IngredientsAsync(o, ct).ConfigureAwait(false))
            {
                var p = await db.Set<Product>().AsNoTracking().FirstAsync(x => x.Id == pid, ct).ConfigureAwait(false);
                var u = await db.Set<Unit>().AsNoTracking().Where(x => x.Id == p.BaseUnitId).Select(x => x.Symbol).FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? "";
                var onHand = await db.Set<StockBalance>().AsNoTracking().Where(b => b.WarehouseId == o.WarehouseId && b.ProductId == pid && b.VariantId == variant)
                    .SumAsync(b => b.QtyOnHand, ct).ConfigureAwait(false);
                ingredients.Add(new ProductionIngredientDto(pid, p.Code, p.Name, qty, u, onHand));
            }
        }

        var unitCost = o.ProducedQty > 0 ? Math.Round(o.IngredientCost / o.ProducedQty, 4) : 0;
        return new ProductionOrderDto(o.Id, o.Number, o.ProductId, product.Name, unit, o.PlannedQty, o.ProducedQty, o.WarehouseId, warehouse, o.Date, (int)o.Status,
            o.IngredientCost, unitCost, o.LotNo, o.ExpiryDate, o.Note, ingredients);
    }

    // ---- plans -------------------------------------------------------------------------------

    public async Task<ProductionPlanDto?> PlanAsync(DateOnly date, Guid warehouseId, CancellationToken ct = default)
    {
        var plan = await db.Set<ProductionPlan>().AsNoTracking().FirstOrDefaultAsync(p => p.Date == date && p.WarehouseId == warehouseId && !p.IsDeleted, ct)
            .ConfigureAwait(false);
        return plan is null ? null : await PlanDtoAsync(plan, ct).ConfigureAwait(false);
    }

    private async Task<ProductionPlanDto> PlanDtoAsync(ProductionPlan plan, CancellationToken ct)
    {
        var lines = await db.Set<ProductionPlanLine>().AsNoTracking().Where(l => l.PlanId == plan.Id).ToListAsync(ct).ConfigureAwait(false);
        var ids = lines.Select(l => l.ProductId).ToList();
        var names = await db.Set<Product>().AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct).ConfigureAwait(false);
        var orders = await db.Set<ProductionOrder>().CountAsync(o => o.PlanId == plan.Id && o.Status != ProductionStatus.Cancelled, ct).ConfigureAwait(false);
        return new ProductionPlanDto(plan.Id, plan.Date, plan.WarehouseId, plan.ExpectedGuests, plan.Note,
            lines.Select(l => new ProductionPlanLineDto(l.ProductId, names.GetValueOrDefault(l.ProductId) ?? "?", l.PerGuest, l.Extra, Qty(plan, l))).ToList(), orders);
    }

    private static decimal Qty(ProductionPlan plan, ProductionPlanLine l) => Math.Round((l.PerGuest * plan.ExpectedGuests) + l.Extra, 3);

    public async Task<InventoryResult> SavePlanAsync(SaveProductionPlanRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.ExpectedGuests < 0 || r.Lines is null || r.Lines.Any(l => l.PerGuest < 0 || l.Extra < 0))
        {
            return InventoryResult.Fail("plan.invalid", "Enter the expected guests and amounts of zero or more.");
        }

        var plan = await db.Set<ProductionPlan>().FirstOrDefaultAsync(p => p.Date == r.Date && p.WarehouseId == r.WarehouseId && !p.IsDeleted, ct).ConfigureAwait(false);
        if (plan is null)
        {
            plan = new ProductionPlan(r.Date, r.WarehouseId, r.ExpectedGuests);
            db.Add(plan);
        }
        else
        {
            db.RemoveRange(await db.Set<ProductionPlanLine>().Where(l => l.PlanId == plan.Id).ToListAsync(ct).ConfigureAwait(false));
        }

        (plan.ExpectedGuests, plan.Note) = (r.ExpectedGuests, string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim());
        foreach (var l in r.Lines.Where(l => l.PerGuest > 0 || l.Extra > 0))
        {
            db.Add(new ProductionPlanLine(plan.Id, l.ProductId, l.PerGuest, l.Extra));
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(plan.Id);
    }

    /// <summary>Production orders for every line of the plan not ordered yet (expected guests × per guest + extra).</summary>
    public async Task<InventoryResult> CreateOrdersAsync(Guid planId, CancellationToken ct = default)
    {
        var plan = await db.Set<ProductionPlan>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == planId, ct).ConfigureAwait(false);
        if (plan is null)
        {
            return InventoryResult.Fail("plan.not_found", "Plan not found.");
        }

        var done = await db.Set<ProductionOrder>().Where(o => o.PlanId == planId && o.Status != ProductionStatus.Cancelled).Select(o => o.ProductId).ToListAsync(ct)
            .ConfigureAwait(false);

        foreach (var l in await db.Set<ProductionPlanLine>().AsNoTracking().Where(l => l.PlanId == planId).ToListAsync(ct).ConfigureAwait(false))
        {
            if (done.Contains(l.ProductId) || Qty(plan, l) <= 0)
            {
                continue;
            }

            var r = await CreateAsync(new CreateProductionOrderRequest(l.ProductId, null, Qty(plan, l), plan.WarehouseId, plan.Date, $"Plan {plan.Date:dd/MM}"), ct)
                .ConfigureAwait(false);
            if (!r.Success)
            {
                return r;
            }

            var order = await db.Set<ProductionOrder>().FirstAsync(o => o.Id == r.Id, ct).ConfigureAwait(false);
            order.PlanId = planId;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

        }

        return InventoryResult.Ok(planId);
    }

    // ---- report and prints -------------------------------------------------------------------

    /// <summary>Completed production per item: planned vs produced (yield), ingredient cost and cost per unit.</summary>
    public async Task<IReadOnlyList<ProductionReportRowDto>> ReportAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var orders = await db.Set<ProductionOrder>().AsNoTracking().Where(o => o.Date >= from && o.Date <= to && o.Status == ProductionStatus.Completed)
            .ToListAsync(ct).ConfigureAwait(false);
        var ids = orders.Select(o => o.ProductId).Distinct().ToList();
        var names = await db.Set<Product>().AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct).ConfigureAwait(false);
        return orders.GroupBy(o => o.ProductId).Select(g =>
        {
            var (planned, produced, cost) = (g.Sum(o => o.PlannedQty), g.Sum(o => o.ProducedQty), g.Sum(o => o.IngredientCost));
            return new ProductionReportRowDto(g.Key, names.GetValueOrDefault(g.Key) ?? "?", g.Count(), planned, produced, cost, produced == 0 ? 0 : Math.Round(cost / produced, 4),
                planned == 0 ? 0 : Math.Round(produced / planned * 100, 1));
        }).OrderBy(r => r.Product, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>Production order sheet (#72): what to make, the ingredients to fetch, signatures.</summary>
    public async Task<RenderedDocument?> SheetAsync(Guid id, CancellationToken ct = default)
    {
        var o = await GetAsync(id, ct).ConfigureAwait(false);
        if (o is null)
        {
            return null;
        }

        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var pt = b.Language.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        string W(string en, string p) => pt ? p : en;
        string Q(decimal v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        return Layouts.A4(b, W("Production order", "Ordem de produção"), o.Number, o.Date, c => c.Column(col =>
        {
            col.Spacing(4);
            col.Item().Text($"{o.Product}: {Q(o.PlannedQty)} {o.Unit}").FontSize(14).Bold();
            col.Item().Text($"{W("Kitchen", "Cozinha")}: {o.Warehouse}");
            if (o.Note is { } note)
            {
                col.Item().Text(note).Italic();
            }

            col.Item().PaddingTop(8).Table(t =>
            {
                t.ColumnsDefinition(cd =>
                {
                    cd.ConstantColumn(70);
                    cd.RelativeColumn();
                    cd.ConstantColumn(80);
                    cd.ConstantColumn(40);
                    cd.ConstantColumn(80);
                    cd.ConstantColumn(70);
                });
                foreach (var (h, right) in new[] { (W("Code", "Código"), false), (W("Ingredient", "Ingrediente"), false), (W("Qty", "Qtd"), true), (string.Empty, false),
                             (W("In stock", "Em stock"), true), (W("Taken", "Retirado"), true) })
                {
                    var cell = t.Cell().BorderBottom(0.8f).PaddingBottom(2);
                    (right ? cell.AlignRight() : cell).Text(h).Bold();
                }

                foreach (var i in o.Ingredients)
                {
                    t.Cell().PaddingVertical(3).Text(i.Code);
                    t.Cell().PaddingVertical(3).Text(i.Name);
                    t.Cell().PaddingVertical(3).AlignRight().Text(Q(i.Qty));
                    t.Cell().PaddingVertical(3).PaddingLeft(3).Text(i.Unit);
                    var stockCell = t.Cell().PaddingVertical(3).AlignRight().Text(Q(i.OnHand));
                    if (i.OnHand < i.Qty)
                    {
                        stockCell.FontColor(Colors.Red.Medium).Bold();
                    }

                    t.Cell().PaddingVertical(3).BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten1).Text(string.Empty);
                }
            });
            col.Item().PaddingTop(16).Text($"{W("Produced", "Produzido")}: ________ {o.Unit}      {W("Lot", "Lote")}: ________      {W("Expiry", "Validade")}: ________");
            col.Item().PaddingTop(30).Row(r =>
            {
                r.RelativeItem().Column(s => { s.Item().LineHorizontal(0.5f); s.Item().Text(W("Cook", "Cozinheiro")).FontSize(8); });
                r.ConstantItem(40);
                r.RelativeItem().Column(s => { s.Item().LineHorizontal(0.5f); s.Item().Text(W("Checked by", "Verificado por")).FontSize(8); });
            });
        }));
    }
}
