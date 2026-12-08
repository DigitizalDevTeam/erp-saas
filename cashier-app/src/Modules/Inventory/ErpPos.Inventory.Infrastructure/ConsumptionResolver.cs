using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>
/// The one place that decides what a sale line takes from stock (PRODUCTS-INVENTORY §3.5, fixes P6):
/// chosen options (and their own recipes), kit components, the approved recipe of a dish (with
/// chosen substitutions, loss % and yield), or the product itself. POS, invoices, kitchen
/// production and the availability check all use it, so they can never disagree.
/// </summary>
public sealed class ConsumptionResolver(ErpPosDbContext db, UnitConverter units)
{
    private const int MaxDepth = 8;

    public async Task<ResolveResult> ResolveAsync(SaleLineRequest line, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Qty <= 0)
        {
            return Fail("resolve.qty", "The quantity must be above zero.");
        }

        var totals = new Dictionary<(Guid Product, Guid Variant), decimal>();
        var error = await AddAsync(line.ProductId, line.VariantId ?? Guid.Empty, line.Qty, line.Options, line.Substitutions, 0, totals, ct).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        var ids = totals.Keys.Select(k => k.Product).Distinct().ToList();
        var products = await db.Set<Product>().AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        var symbols = await db.Set<Unit>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Symbol, ct).ConfigureAwait(false);
        var variantIds = totals.Keys.Select(k => k.Variant).Where(v => v != Guid.Empty).ToList();
        var labels = await db.Set<Variant>().AsNoTracking().Where(v => variantIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct).ConfigureAwait(false);
        return new ResolveResult(true, null, null, totals.Select(t =>
        {
            var p = products[t.Key.Product];
            var name = t.Key.Variant == Guid.Empty ? p.Name : $"{p.Name} ({labels.GetValueOrDefault(t.Key.Variant)})";
            return new ConsumptionDto(p.Id, t.Key.Variant == Guid.Empty ? null : t.Key.Variant, name, Math.Round(t.Value, 6), symbols.GetValueOrDefault(p.BaseUnitId) ?? "?");
        }).OrderBy(c => c.Product, StringComparer.CurrentCultureIgnoreCase).ToList());
    }

    /// <summary>
    /// How many of a line could be sold from each warehouse: limited by the component that runs out
    /// first (decimals, not rounded down: fixes P18). Components that may go negative don't limit.
    /// </summary>
    public async Task<(ResolveResult Resolved, IReadOnlyList<WarehouseAvailability> Warehouses)> AvailabilityAsync(
        SaleLineRequest line, IReadOnlyCollection<Guid> warehouseIds, CancellationToken ct = default)
    {
        var resolved = await ResolveAsync(line, ct).ConfigureAwait(false);
        if (!resolved.Success)
        {
            return (resolved, []);
        }

        var productIds = resolved.Consumptions.Select(c => c.ProductId).ToList();
        var products = await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        var warehouses = await db.Set<Warehouse>().AsNoTracking().Where(w => warehouseIds.Contains(w.Id)).OrderBy(w => w.Sort).ThenBy(w => w.Name).ToListAsync(ct).ConfigureAwait(false);
        var balances = await db.Set<StockBalance>().AsNoTracking()
            .Where(b => warehouseIds.Contains(b.WarehouseId) && productIds.Contains(b.ProductId))
            .GroupBy(b => new { b.WarehouseId, b.ProductId, b.VariantId })
            .Select(g => new { g.Key.WarehouseId, g.Key.ProductId, g.Key.VariantId, Qty = g.Sum(b => b.QtyOnHand) })
            .ToListAsync(ct).ConfigureAwait(false);

        var result = new List<WarehouseAvailability>();
        foreach (var w in warehouses)
        {
            decimal? sellable = null;
            ConsumptionDto? limiting = null;
            decimal limitingHave = 0;
            foreach (var c in resolved.Consumptions)
            {
                var p = products[c.ProductId];
                var tracked = p.Tracking != StockTracking.None;
                if (!tracked && (p.AllowNegative || w.AllowNegative == true))
                {
                    continue; // may go below zero: never the limit
                }

                var have = balances.Where(b => b.WarehouseId == w.Id && b.ProductId == c.ProductId && b.VariantId == (c.VariantId ?? Guid.Empty)).Sum(b => b.Qty);
                var perUnit = c.Qty / line.Qty;
                var canMake = perUnit <= 0 ? decimal.MaxValue : Math.Max(0, have) / perUnit;
                if (sellable is null || canMake < sellable)
                {
                    sellable = canMake;
                    limiting = c;
                    limitingHave = Math.Max(0, have);
                }
            }

            result.Add(new WarehouseAvailability(w.Id, w.Name, sellable is null ? null : Math.Round(sellable.Value, 3),
                sellable is null || sellable >= line.Qty, limiting?.Product, limiting is null ? null : Math.Round(limitingHave, 3),
                limiting?.Qty, limiting?.Unit));
        }

        return (resolved, result);
    }

    // ---- the ladder ---------------------------------------------------------------------------

    private async Task<ResolveResult?> AddAsync(Guid productId, Guid variantId, decimal qty, IReadOnlyList<ChosenOption>? options,
        IReadOnlyList<Substitution>? substitutions, int depth, Dictionary<(Guid, Guid), decimal> totals, CancellationToken ct)
    {
        if (depth > MaxDepth)
        {
            return Fail("resolve.cycle", "A kit, option or recipe contains itself (directly or through others).");
        }

        var product = await db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId && !p.IsDeleted, ct).ConfigureAwait(false);
        if (product is null)
        {
            return Fail("resolve.product", "Unknown product.");
        }

        var hasVariants = await db.Set<Variant>().AnyAsync(v => v.ProductId == productId && v.IsActive && !v.IsDeleted, ct).ConfigureAwait(false);
        if (hasVariants && variantId == Guid.Empty)
        {
            return Fail("resolve.variant", $"{product.Name}: choose the variant.");
        }

        if (variantId != Guid.Empty && !await db.Set<Variant>().AnyAsync(v => v.Id == variantId && v.ProductId == productId, ct).ConfigureAwait(false))
        {
            return Fail("resolve.variant", $"{product.Name}: unknown variant.");
        }

        // 1. Chosen options: each is another product (which may itself be a dish or a kit).
        if (options is { Count: > 0 } || depth == 0)
        {
            var optionError = await AddOptionsAsync(product, qty, options ?? [], depth, totals, ct).ConfigureAwait(false);
            if (optionError is not null)
            {
                return optionError;
            }
        }

        // 2. The product itself, by kind.
        switch (product.Kind)
        {
            case ProductKind.Kit:
                var components = await db.Set<KitComponent>().AsNoTracking().Where(k => k.KitProductId == productId && !k.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
                foreach (var k in components)
                {
                    var perKit = await units.ToBaseAsync(k.ComponentProductId, k.UnitId, k.Qty, ct).ConfigureAwait(false);
                    if (perKit is null)
                    {
                        return Fail("resolve.unit", $"{product.Name}: a component's unit can't be converted.");
                    }

                    var error = await AddAsync(k.ComponentProductId, k.ComponentVariantId, perKit.Value * qty, null, null, depth + 1, totals, ct).ConfigureAwait(false);
                    if (error is not null)
                    {
                        return error;
                    }
                }

                return null;

            case ProductKind.Composite:
                return await AddRecipeAsync(product, variantId, qty, substitutions, depth, totals, ct).ConfigureAwait(false);

            case ProductKind.Service:
                return null;

            default:
                if (product.TrackStock)
                {
                    totals[(productId, variantId)] = totals.GetValueOrDefault((productId, variantId)) + qty;
                }

                return null;
        }
    }

    private async Task<ResolveResult?> AddOptionsAsync(Product product, decimal qty, IReadOnlyList<ChosenOption> chosen, int depth,
        Dictionary<(Guid, Guid), decimal> totals, CancellationToken ct)
    {
        var groups = await db.Set<OptionGroup>().AsNoTracking().Where(g => g.ProductId == product.Id && !g.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
        var groupIds = groups.Select(g => g.Id).ToList();
        var choices = await db.Set<OptionChoice>().AsNoTracking().Where(c => groupIds.Contains(c.GroupId) && !c.IsDeleted).ToDictionaryAsync(c => c.Id, ct).ConfigureAwait(false);
        foreach (var pick in chosen)
        {
            if (!choices.ContainsKey(pick.ChoiceId) || pick.Qty <= 0)
            {
                return Fail("resolve.option", $"{product.Name}: an option doesn't belong to this product.");
            }
        }

        foreach (var group in groups)
        {
            var picked = chosen.Where(c => choices[c.ChoiceId].GroupId == group.Id).Sum(c => (int)Math.Ceiling(c.Qty));
            var min = Math.Max(group.MinChoices, group.Required ? 1 : 0);
            if (picked < min || (group.MaxChoices > 0 && picked > group.MaxChoices))
            {
                return Fail("resolve.option_count", group.MaxChoices > 0
                    ? $"{product.Name}: choose {min} to {group.MaxChoices} in \"{group.Name}\"."
                    : $"{product.Name}: choose at least {min} in \"{group.Name}\".");
            }
        }

        foreach (var pick in chosen)
        {
            var choice = choices[pick.ChoiceId];
            var per = await units.ToBaseAsync(choice.OptionProductId, choice.UnitId, choice.Qty, ct).ConfigureAwait(false);
            if (per is null)
            {
                return Fail("resolve.unit", $"{product.Name}: an option's unit can't be converted.");
            }

            var error = await AddAsync(choice.OptionProductId, choice.OptionVariantId, per.Value * pick.Qty * qty, null, null, depth + 1, totals, ct).ConfigureAwait(false);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    private async Task<ResolveResult?> AddRecipeAsync(Product product, Guid variantId, decimal qty, IReadOnlyList<Substitution>? substitutions, int depth,
        Dictionary<(Guid, Guid), decimal> totals, CancellationToken ct)
    {
        var recipe = await ApprovedRecipeAsync(product.Id, variantId, ct).ConfigureAwait(false);
        if (recipe is null)
        {
            return Fail("resolve.recipe", $"{product.Name} has no approved recipe.");
        }

        var yieldBase = await units.ToBaseAsync(product.Id, recipe.YieldUnitId, recipe.YieldQty, ct).ConfigureAwait(false);
        if (yieldBase is not > 0)
        {
            return Fail("resolve.unit", $"{product.Name}: the recipe yield can't be converted to the product's unit.");
        }

        var lines = await db.Set<RecipeLine>().AsNoTracking().Where(l => l.RecipeId == recipe.Id && !l.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
        foreach (var line in lines)
        {
            var (ingredient, ingredientVariant, lineQty, unit) = (line.IngredientProductId, line.IngredientVariantId, line.Qty, line.UnitId);
            if (substitutions?.FirstOrDefault(s => s.RecipeLineId == line.Id) is { } sub)
            {
                var alt = await db.Set<RecipeAlternative>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == sub.AlternativeId && a.RecipeLineId == line.Id, ct).ConfigureAwait(false);
                if (alt is null)
                {
                    return Fail("resolve.substitution", $"{product.Name}: unknown alternative ingredient.");
                }

                (ingredient, ingredientVariant, lineQty, unit) = (alt.AlternativeProductId, Guid.Empty, alt.Qty, alt.UnitId);
            }

            var perYield = await units.ToBaseAsync(ingredient, unit, lineQty, ct).ConfigureAwait(false);
            if (perYield is null)
            {
                return Fail("resolve.unit", $"{product.Name}: an ingredient's unit can't be converted.");
            }

            var needed = perYield.Value * (1 + (line.LossPct / 100m)) / yieldBase.Value * qty;
            var error = await AddAsync(ingredient, ingredientVariant, needed, null, null, depth + 1, totals, ct).ConfigureAwait(false);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    /// <summary>The approved recipe of the variant, else the product's general one.</summary>
    public async Task<Recipe?> ApprovedRecipeAsync(Guid productId, Guid variantId, CancellationToken ct) =>
        await db.Set<Recipe>().AsNoTracking()
            .Where(r => r.ProductId == productId && r.Status == RecipeStatus.Approved && !r.IsDeleted && (r.VariantId == variantId || r.VariantId == Guid.Empty))
            .OrderByDescending(r => r.VariantId != Guid.Empty).FirstOrDefaultAsync(ct).ConfigureAwait(false);

    private static ResolveResult Fail(string code, string message) => new(false, code, message, []);
}
