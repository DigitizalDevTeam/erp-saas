using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>
/// Kitchen cost control (erp-saas "Cost Control"): per dish with an approved recipe, the expected cost of one
/// portion (ingredients with their loss, at average stock cost) against the sale price without VAT, its food-cost
/// band, and the actual cost from the latest completed production order. Dishes in a bad / very bad band are the
/// alerts. Always computed from current prices, so a price change shows at once.
/// </summary>
public sealed class CostControlService(ErpPosDbContext db, UnitConverter units, ITaxDirectory taxes)
{
    public async Task<IReadOnlyList<DishCostDto>> DishesAsync(string? search, bool alertsOnly, CancellationToken ct = default)
    {
        // Latest approved recipe per dish (the dish itself, not a variant's own recipe).
        var recipes = (await db.Set<Recipe>().AsNoTracking().Where(r => r.Status == RecipeStatus.Approved && r.VariantId == Guid.Empty)
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(r => r.ProductId).Select(g => g.OrderByDescending(r => r.RecipeVersion).First()).ToList();
        var productIds = recipes.Select(r => r.ProductId).ToList();
        var dishes = await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        var rates = (await taxes.ListActiveAsync(ct).ConfigureAwait(false)).ToDictionary(t => t.Id, t => t.RatePercent);
        var productTaxes = (await db.Set<ProductTax>().AsNoTracking().Where(t => productIds.Contains(t.ProductId) && !t.IsDeleted)
                .Select(t => new { t.ProductId, t.TaxCodeId }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(t => t.ProductId).ToDictionary(g => g.Key, g => g.Sum(t => rates.GetValueOrDefault(t.TaxCodeId)));
        var actual = (await db.Set<ProductionOrder>().AsNoTracking().Where(o => productIds.Contains(o.ProductId) && o.Status == ProductionStatus.Completed && o.ProducedQty > 0)
                .Select(o => new { o.ProductId, o.CompletedAtUtc, o.IngredientCost, o.ProducedQty }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(o => o.ProductId).ToDictionary(g => g.Key, g => g.OrderByDescending(o => o.CompletedAtUtc).First());

        var term = search?.Trim();
        var list = new List<DishCostDto>();
        foreach (var recipe in recipes)
        {
            if (!dishes.TryGetValue(recipe.ProductId, out var dish)
                || (!string.IsNullOrEmpty(term) && !dish.Name.Contains(term, StringComparison.OrdinalIgnoreCase) && !dish.Code.Contains(term, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var portion = await PortionCostAsync(recipe, ct).ConfigureAwait(false);
            var rate = productTaxes.GetValueOrDefault(dish.Id);
            var net = dish.PriceIncludesTax && rate > 0 ? Math.Round(dish.SalePrice / (1 + (rate / 100)), 2) : dish.SalePrice;
            var pct = net == 0 ? 0 : Math.Round(portion / net * 100, 1);
            var band = FoodCostBands.Of(pct);
            decimal? actualUnit = actual.TryGetValue(dish.Id, out var a) ? Math.Round(a.IngredientCost / a.ProducedQty, 4) : null;
            decimal? actualPct = actualUnit is { } u && net != 0 ? Math.Round(u / net * 100, 1) : null;
            int? actualBand = actualPct is { } ap ? FoodCostBands.Of(ap) : null;
            var alert = FoodCostBands.IsAlert(band) || (actualBand is { } ab && FoodCostBands.IsAlert(ab));
            if (!alertsOnly || alert)
            {
                list.Add(new DishCostDto(dish.Id, dish.Code, dish.Name, recipe.RecipeVersion, dish.SalePrice, net, Math.Round(portion, 4), pct, band,
                    actualUnit, actualPct, actualBand, alert));
            }
        }

        return list.OrderByDescending(d => Math.Max(d.Band, d.ActualBand ?? 0)).ThenByDescending(d => d.FoodCostPct).ToList();
    }

    /// <summary>Cost of one base unit of the dish from its recipe.</summary>
    private async Task<decimal> PortionCostAsync(Recipe recipe, CancellationToken ct)
    {
        var yieldBase = await units.ToBaseAsync(recipe.ProductId, recipe.YieldUnitId, recipe.YieldQty, ct).ConfigureAwait(false) ?? recipe.YieldQty;
        if (yieldBase <= 0)
        {
            return 0;
        }

        var total = 0m;
        foreach (var l in await db.Set<RecipeLine>().AsNoTracking().Where(x => x.RecipeId == recipe.Id).ToListAsync(ct).ConfigureAwait(false))
        {
            var qty = await units.ToBaseAsync(l.IngredientProductId, l.UnitId, l.Qty, ct).ConfigureAwait(false) ?? l.Qty;
            total += qty * (1 + (l.LossPct / 100)) * await UnitCostAsync(l.IngredientProductId, l.IngredientVariantId, ct).ConfigureAwait(false);
        }

        return total / yieldBase;
    }

    /// <summary>Average stock cost across warehouses (weighted by quantity), else the product's cost price.</summary>
    private async Task<decimal> UnitCostAsync(Guid productId, Guid variantId, CancellationToken ct)
    {
        var costs = await db.Set<StockCost>().AsNoTracking().Where(c => c.ProductId == productId && c.VariantId == variantId && c.AvgCost > 0)
            .Select(c => new { c.QtyOnHand, c.AvgCost }).ToListAsync(ct).ConfigureAwait(false);
        var withStock = costs.Where(c => c.QtyOnHand > 0).ToList();
        if (withStock.Count > 0)
        {
            return withStock.Sum(c => c.QtyOnHand * c.AvgCost) / withStock.Sum(c => c.QtyOnHand);
        }

        if (costs.Count > 0)
        {
            return costs.Average(c => c.AvgCost);
        }

        return await db.Set<Product>().AsNoTracking().Where(p => p.Id == productId).Select(p => p.CostPrice).FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }
}
