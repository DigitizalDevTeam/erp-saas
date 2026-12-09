using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>
/// Daily specials (erp-saas "Daily Specials"): the chef plans plates of the day per week; a guest can also get a
/// dish made up on the spot. Each special has its own product, hidden from the POS except on its date, with an
/// approved recipe (the menu dish's, or the ingredients entered), so a sale takes stock like any other dish.
/// </summary>
public sealed class DailySpecialService(ErpPosDbContext db, IClock clock, ICurrentActor actor)
{
    public async Task<IReadOnlyList<DailySpecialDto>> ListAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var specials = await db.Set<DailySpecial>().AsNoTracking().Where(s => s.Date >= from && s.Date <= to)
            .OrderBy(s => s.Date).ThenBy(s => s.Kind).ToListAsync(ct).ConfigureAwait(false);
        var ids = specials.Select(s => s.ProductId).Concat(specials.Where(s => s.SourceProductId != null).Select(s => s.SourceProductId!.Value)).Distinct().ToList();
        var names = await db.Set<Product>().AsNoTracking().IgnoreQueryFilters().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct).ConfigureAwait(false);
        return specials.Select(s => new DailySpecialDto(s.Id, s.Date, s.ProductId, names.GetValueOrDefault(s.ProductId) ?? "?",
            s.SourceProductId is { } src ? names.GetValueOrDefault(src) : null, (int)s.Kind, s.Price, s.PlannedQty, (int)s.Status, s.Note)).ToList();
    }

    /// <summary>A plate of the day from a menu dish, at its own price, for one date.</summary>
    public Task<InventoryResult> CreateFromDishAsync(CreateSpecialRequest r, CancellationToken ct = default) => InventoryTransaction.RunAsync(db, async () =>
    {
        if (r.Price < 0 || r.PlannedQty < 0)
        {
            return InventoryResult.Fail("special.values", "Enter a price and the planned portions.");
        }

        var source = await db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == r.SourceProductId && p.IsActive, ct).ConfigureAwait(false);
        if (source is null || source.Kind is ProductKind.Ingredient or ProductKind.Service)
        {
            return InventoryResult.Fail("special.dish", "Choose a dish from the menu.");
        }

        var product = await NewProductAsync(r.Date, source.Name, r.Price, source.PriceIncludesTax, source.BaseUnitId, source.CategoryId, source.ProductionZone,
            source.PrepMinutes, ct).ConfigureAwait(false);
        var taxes = await db.Set<ProductTax>().AsNoTracking().Where(t => t.ProductId == source.Id && !t.IsDeleted).Select(t => t.TaxCodeId).ToListAsync(ct).ConfigureAwait(false);
        db.AddRange(taxes.Select(t => new ProductTax(product.Id, t)));

        // The dish's own recipe, or "one portion of the dish" when it is a prepared item kept in stock.
        var recipe = await db.Set<Recipe>().AsNoTracking().Where(x => x.ProductId == source.Id && x.VariantId == Guid.Empty && x.Status == RecipeStatus.Approved)
            .OrderByDescending(x => x.RecipeVersion).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var copy = Approved(new Recipe(product.Id, Guid.Empty, 1, recipe?.YieldQty ?? 1, recipe?.YieldUnitId ?? source.BaseUnitId));
        db.Add(copy);
        if (recipe is not null)
        {
            foreach (var l in await db.Set<RecipeLine>().AsNoTracking().Where(x => x.RecipeId == recipe.Id).ToListAsync(ct).ConfigureAwait(false))
            {
                db.Add(new RecipeLine(copy.Id, l.IngredientProductId, l.Qty, l.UnitId) { IngredientVariantId = l.IngredientVariantId, LossPct = l.LossPct, Sort = l.Sort });
            }
        }
        else
        {
            db.Add(new RecipeLine(copy.Id, source.Id, 1, source.BaseUnitId));
        }

        var special = new DailySpecial(r.Date, product.Id, source.Id, DailySpecialKind.FromDish, r.Price, r.PlannedQty) { Note = Clean(r.Note) };
        db.Add(special);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(special.Id);
    }, ct);

    /// <summary>A dish made up for a guest (erp-saas example: boiled fish = fish, water, salt), sellable at once.</summary>
    public Task<InventoryResult> CreateOnTheSpotAsync(CreateOnTheSpotRequest r, CancellationToken ct = default) => InventoryTransaction.RunAsync(db, async () =>
    {
        if (string.IsNullOrWhiteSpace(r.Name) || r.Price < 0)
        {
            return InventoryResult.Fail("special.values", "Enter the dish name and its price.");
        }

        var lines = r.Ingredients.Where(i => i.Qty > 0).ToList();
        if (lines.Count == 0)
        {
            return InventoryResult.Fail("special.ingredients", "Enter at least one ingredient.");
        }

        var ingredientIds = lines.Select(i => i.ProductId).Distinct().ToList();
        if (await db.Set<Product>().CountAsync(p => ingredientIds.Contains(p.Id) && p.IsActive && p.TrackStock, ct).ConfigureAwait(false) != ingredientIds.Count)
        {
            return InventoryResult.Fail("special.ingredients", "Each ingredient must be a stock product.");
        }

        var product = await NewProductAsync(r.Date, r.Name.Trim(), r.Price, true, r.BaseUnitId, r.CategoryId, (ProductionZone)r.ProductionZone, null, ct).ConfigureAwait(false);
        db.AddRange(r.TaxCodeIds.Distinct().Select(t => new ProductTax(product.Id, t)));
        var recipe = Approved(new Recipe(product.Id, Guid.Empty, 1, 1, r.BaseUnitId));
        db.Add(recipe);
        var sort = 0;
        db.AddRange(lines.Select(i => new RecipeLine(recipe.Id, i.ProductId, i.Qty, i.UnitId) { Sort = sort++ }));
        var special = new DailySpecial(r.Date, product.Id, null, DailySpecialKind.OnTheSpot, r.Price, r.PlannedQty) { Note = Clean(r.Note) };
        db.Add(special);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(special.Id);
    }, ct);

    public async Task<InventoryResult> CancelAsync(Guid id, CancellationToken ct = default)
    {
        var special = await db.Set<DailySpecial>().FirstOrDefaultAsync(s => s.Id == id, ct).ConfigureAwait(false);
        if (special is null)
        {
            return InventoryResult.Fail("special.missing", "The special was not found.");
        }

        special.Status = DailySpecialStatus.Cancelled;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(id);
    }

    /// <summary>The special's own product: a composite dish, hidden from the POS except on its date.</summary>
    private async Task<Product> NewProductAsync(DateOnly date, string name, decimal price, bool priceIncludesTax, Guid baseUnitId, Guid? categoryId,
        ProductionZone zone, int? prepMinutes, CancellationToken ct)
    {
        var prefix = $"SP{date:yyMMdd}-";
        var taken = await db.Set<Product>().IgnoreQueryFilters().CountAsync(p => p.Code.StartsWith(prefix), ct).ConfigureAwait(false);
        var product = new Product(ProductKind.Composite, prefix + (taken + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture), name, baseUnitId)
        {
            SalePrice = price,
            PriceIncludesTax = priceIncludesTax,
            CategoryId = categoryId,
            ShowOnPos = false,
            TrackStock = false,
            ProductionZone = zone,
            PrepMinutes = prepMinutes,
        };
        db.Add(product);
        return product;
    }

    private Recipe Approved(Recipe recipe)
    {
        recipe.Status = RecipeStatus.Approved;
        recipe.ApprovedBy = actor.UserId;
        recipe.ApprovedAtUtc = clock.UtcNow.UtcDateTime;
        return recipe;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
