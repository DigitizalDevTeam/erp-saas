using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>
/// The POS catalogue: products marked "show on POS" (and their categories), with variants and barcodes, and what the
/// ERP SaaS product card shows: type, "does not affect stock", options / ingredients / variants counts and the stock
/// the active warehouse can sell (ProductServiceController::posDisplayStockQty).
/// </summary>
internal static class PosCatalog
{
    public static async Task<PosCatalogDto> BuildAsync(ErpPosDbContext db, Guid? warehouseId, CancellationToken ct)
    {
        // Today's plates of the day: their own products are hidden from the POS on every other day.
        var today = DateOnly.FromDateTime(DateTime.Now);
        var specialIds = await db.Set<DailySpecial>().AsNoTracking().Where(s => s.Date == today && s.Status == DailySpecialStatus.Active)
            .Select(s => s.ProductId).ToListAsync(ct).ConfigureAwait(false);
        var products = await db.Set<Product>().AsNoTracking()
            .Where(p => !p.IsDeleted && p.IsActive && (p.ShowOnPos || specialIds.Contains(p.Id)) && p.Kind != ProductKind.Ingredient)
            .OrderBy(p => p.Name).ToListAsync(ct).ConfigureAwait(false);
        var ids = products.Select(p => p.Id).ToList();
        var variants = (await db.Set<Variant>().AsNoTracking().Where(v => ids.Contains(v.ProductId) && v.IsActive && !v.IsDeleted)
            .OrderBy(v => v.Sort).ToListAsync(ct).ConfigureAwait(false)).ToLookup(v => v.ProductId);
        var barcodes = (await db.Set<Barcode>().AsNoTracking().Where(b => ids.Contains(b.ProductId) && !b.IsDeleted)
            .ToListAsync(ct).ConfigureAwait(false)).ToLookup(b => b.ProductId);

        // Options: the choices offered on each product (count on the card; option stock when the product has none).
        var choices = (await db.Set<OptionGroup>().AsNoTracking().Where(g => ids.Contains(g.ProductId) && !g.IsDeleted)
            .Join(db.Set<OptionChoice>().AsNoTracking().Where(c => !c.IsDeleted), g => g.Id, c => c.GroupId, (g, c) => new { g.ProductId, c.OptionProductId })
            .ToListAsync(ct).ConfigureAwait(false)).ToLookup(x => x.ProductId, x => x.OptionProductId);
        var withOptions = (await db.Set<OptionGroup>().AsNoTracking().Where(g => ids.Contains(g.ProductId) && !g.IsDeleted)
            .Select(g => g.ProductId).Distinct().ToListAsync(ct).ConfigureAwait(false)).ToHashSet();

        // Ingredients of the approved recipe (per serving, loss included) and kit components.
        var recipes = await db.Set<Recipe>().AsNoTracking().Where(r => ids.Contains(r.ProductId) && r.Status == RecipeStatus.Approved && !r.IsDeleted)
            .ToListAsync(ct).ConfigureAwait(false);
        var recipeIds = recipes.Select(r => r.Id).ToList();
        var recipeLines = (await db.Set<RecipeLine>().AsNoTracking().Where(l => recipeIds.Contains(l.RecipeId) && !l.IsDeleted)
            .ToListAsync(ct).ConfigureAwait(false)).ToLookup(l => l.RecipeId);
        var ingredients = recipes.GroupBy(r => r.ProductId).ToDictionary(g => g.Key, g =>
        {
            var recipe = g.First();
            var yield = recipe.YieldQty > 0 ? recipe.YieldQty : 1;
            return recipeLines[recipe.Id].Select(l => (Product: l.IngredientProductId, Need: l.Qty * (1 + (l.LossPct / 100)) / yield)).ToList();
        });
        var kits = (await db.Set<KitComponent>().AsNoTracking().Where(k => ids.Contains(k.KitProductId) && !k.IsDeleted)
            .ToListAsync(ct).ConfigureAwait(false)).ToLookup(k => k.KitProductId);

        // On hand in the active warehouse for every product the cards look at.
        var onHand = new Dictionary<Guid, decimal>();
        if (warehouseId is { } wh)
        {
            var wanted = ids.Concat(choices.SelectMany(c => c)).Concat(ingredients.Values.SelectMany(l => l.Select(x => x.Product)))
                .Concat(kits.SelectMany(k => k.Select(c => c.ComponentProductId))).Distinct().ToList();
            onHand = await db.Set<StockBalance>().AsNoTracking().Where(b => b.WarehouseId == wh && wanted.Contains(b.ProductId))
                .GroupBy(b => b.ProductId).Select(g => new { g.Key, Qty = g.Sum(b => b.QtyOnHand) })
                .ToDictionaryAsync(x => x.Key, x => x.Qty, ct).ConfigureAwait(false);
        }

        var units = await db.Set<Unit>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Symbol, ct).ConfigureAwait(false);
        var categoryIds = products.Where(p => p.CategoryId != null).Select(p => p.CategoryId!.Value).Distinct().ToList();
        var categories = await db.Set<Category>().AsNoTracking().Where(c => categoryIds.Contains(c.Id) && c.IsActive && c.ShowOnPos)
            .OrderBy(c => c.Sort).ThenBy(c => c.Name).Select(c => new PosCategoryDto(c.Id, c.Name, c.ParentId, c.Sort)).ToListAsync(ct).ConfigureAwait(false);
        if (specialIds.Count > 0)
        {
            // First on the product bar (the till shows its own translated name for this category).
            categories.Insert(0, new PosCategoryDto(DailySpecialApi.CategoryId, "★", null, int.MinValue));
        }

        return new PosCatalogDto(categories, products.Select(p =>
        {
            var parts = ingredients.GetValueOrDefault(p.Id) ?? [];
            return new PosProductDto(p.Id, p.Code, p.Name,
                specialIds.Contains(p.Id) ? DailySpecialApi.CategoryId : p.CategoryId, (int)p.Kind, p.SalePrice, p.PriceIncludesTax,
                p.PosColor, p.TrackStock, withOptions.Contains(p.Id),
                variants[p.Id].Select(v => new PosVariantDto(v.Id, v.Code, v.Label, v.SalePrice ?? p.SalePrice)).ToList(),
                barcodes[p.Id].Select(b => new PosBarcodeDto(b.Value, b.VariantId, b.QtyPerUnit)).ToList(),
                units.GetValueOrDefault(p.BaseUnitId),
                warehouseId is null ? null : Sellable(p, parts, kits[p.Id].ToList(), choices[p.Id].ToList(), onHand),
                AffectsStock: p.Kind switch { ProductKind.Kit => false, ProductKind.Service or ProductKind.Composite => true, _ => p.TrackStock },
                AllowNegative: p.AllowNegative,
                NeverNegative: p.Tracking != StockTracking.None,
                OptionsCount: choices[p.Id].Count(),
                IngredientsCount: parts.Count,
                VariantsCount: variants[p.Id].Count());
        }).ToList());
    }

    /// <summary>ERP SaaS posDisplayStockQty: kit = scarcest component; dish = servings; else own stock (or best option).</summary>
    private static decimal? Sellable(Product p, List<(Guid Product, decimal Need)> ingredients, List<KitComponent> kit, List<Guid> options,
        Dictionary<Guid, decimal> onHand)
    {
        decimal Have(Guid id) => onHand.GetValueOrDefault(id);
        if (p.Kind == ProductKind.Kit)
        {
            var parts = kit.Where(k => k.Qty > 0).ToList();
            return parts.Count == 0 ? null : Math.Max(0, parts.Min(k => Math.Floor(Have(k.ComponentProductId) / k.Qty)));
        }

        var needs = ingredients.Where(i => i.Need > 0).ToList();
        if (needs.Count > 0)
        {
            return Math.Max(0, needs.Min(i => Math.Floor(Have(i.Product) / i.Need)));
        }

        if (p.Kind == ProductKind.Service)
        {
            return null; // no stock kept
        }

        var own = Math.Floor(Have(p.Id));
        return own == 0 && options.Count > 0 ? Math.Floor(options.Max(Have)) : own;
    }
}
