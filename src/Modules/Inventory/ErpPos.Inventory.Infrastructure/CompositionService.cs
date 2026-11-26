using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>Variants, option groups, kit components and recipes of a product (PRODUCTS-INVENTORY §3.2).</summary>
public sealed class CompositionService(ErpPosDbContext db, UnitConverter units, ConsumptionResolver resolver, ICurrentActor actor, IClock clock)
{
    private const int MaxVariants = 200;

    public async Task<CompositionDto?> GetAsync(Guid productId, CancellationToken ct = default)
    {
        if (!await db.Set<Product>().AnyAsync(p => p.Id == productId && !p.IsDeleted, ct).ConfigureAwait(false))
        {
            return null;
        }

        var names = await db.Set<Product>().AsNoTracking().Select(p => new { p.Id, p.Name }).ToDictionaryAsync(p => p.Id, p => p.Name, ct).ConfigureAwait(false);
        var attributes = await db.Set<VariantAttributeDef>().AsNoTracking().Where(a => a.ProductId == productId && !a.IsDeleted).OrderBy(a => a.Sort)
            .ToListAsync(ct).ConfigureAwait(false);
        var variants = await db.Set<Variant>().AsNoTracking().Where(v => v.ProductId == productId && !v.IsDeleted).OrderBy(v => v.Sort)
            .Select(v => new VariantDto(v.Id, v.Code, v.Label, v.SalePrice, v.CostPrice, v.IsActive)).ToListAsync(ct).ConfigureAwait(false);

        var groups = await db.Set<OptionGroup>().AsNoTracking().Where(g => g.ProductId == productId && !g.IsDeleted).OrderBy(g => g.Sort).ToListAsync(ct).ConfigureAwait(false);
        var groupIds = groups.Select(g => g.Id).ToList();
        var choices = await db.Set<OptionChoice>().AsNoTracking().Where(c => groupIds.Contains(c.GroupId) && !c.IsDeleted).OrderBy(c => c.Sort).ToListAsync(ct).ConfigureAwait(false);

        var kit = await db.Set<KitComponent>().AsNoTracking().Where(k => k.KitProductId == productId && !k.IsDeleted).OrderBy(k => k.Sort).ToListAsync(ct).ConfigureAwait(false);

        var recipes = await db.Set<Recipe>().AsNoTracking().Where(r => r.ProductId == productId && !r.IsDeleted)
            .OrderByDescending(r => r.RecipeVersion).ToListAsync(ct).ConfigureAwait(false);
        var recipeIds = recipes.Select(r => r.Id).ToList();
        var lines = await db.Set<RecipeLine>().AsNoTracking().Where(l => recipeIds.Contains(l.RecipeId) && !l.IsDeleted).OrderBy(l => l.Sort).ToListAsync(ct).ConfigureAwait(false);
        var lineIds = lines.Select(l => l.Id).ToList();
        var alternatives = await db.Set<RecipeAlternative>().AsNoTracking().Where(a => lineIds.Contains(a.RecipeLineId) && !a.IsDeleted).OrderBy(a => a.Sort).ToListAsync(ct).ConfigureAwait(false);

        return new CompositionDto(
            attributes.Select(a => new AttributeDto(a.Name, SplitValues(a.Values))).ToList(),
            variants,
            groups.Select(g => new OptionGroupDto(g.Id, g.Name, g.Required, g.MinChoices, g.MaxChoices, g.Sort,
                choices.Where(c => c.GroupId == g.Id).Select(c => new OptionChoiceDto(c.Id, c.OptionProductId, NullIfEmpty(c.OptionVariantId),
                    names.GetValueOrDefault(c.OptionProductId), c.Qty, c.UnitId, c.Price, c.Sort)).ToList())).ToList(),
            kit.Select(k => new KitComponentDto(k.ComponentProductId, NullIfEmpty(k.ComponentVariantId), names.GetValueOrDefault(k.ComponentProductId), k.Qty, k.UnitId)).ToList(),
            recipes.Select(r => new RecipeDto(r.Id, NullIfEmpty(r.VariantId), r.RecipeVersion, (int)r.Status, r.YieldQty, r.YieldUnitId, r.Note,
                lines.Where(l => l.RecipeId == r.Id).Select(l => new RecipeLineDto(l.Id, l.IngredientProductId, NullIfEmpty(l.IngredientVariantId),
                    names.GetValueOrDefault(l.IngredientProductId), l.Qty, l.UnitId, l.LossPct,
                    alternatives.Where(a => a.RecipeLineId == l.Id).Select(a => new RecipeAlternativeDto(a.Id, a.AlternativeProductId,
                        names.GetValueOrDefault(a.AlternativeProductId), a.Qty, a.UnitId)).ToList())).ToList())).ToList());
    }

    // ---- variants -----------------------------------------------------------------------------

    /// <summary>
    /// Saves the attributes and generates every combination. Existing variants are kept by label
    /// (their stock, barcodes and history stay); combinations that disappear are deactivated, never deleted.
    /// </summary>
    public Task<InventoryResult> SaveVariantsAsync(Guid productId, SaveVariantsRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        return InventoryTransaction.RunAsync(db, async () =>
        {
            var product = await db.Set<Product>().FirstOrDefaultAsync(p => p.Id == productId && !p.IsDeleted, ct).ConfigureAwait(false);
            if (product is null)
            {
                return InventoryResult.Fail("product.not_found", "Product not found.");
            }

            var attributes = r.Attributes.Where(a => !string.IsNullOrWhiteSpace(a.Name))
                .Select(a => new AttributeDto(a.Name.Trim(), a.Values.Select(v => v.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
                .ToList();
            if (attributes.Any(a => a.Values.Count == 0) || attributes.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != attributes.Count)
            {
                return InventoryResult.Fail("variant.attributes", "Each attribute needs a unique name and at least one value.");
            }

            var combinations = attributes.Aggregate((IEnumerable<string>)[string.Empty], (acc, a) => acc.SelectMany(prefix => a.Values.Select(v => prefix.Length == 0 ? v : $"{prefix} / {v}"))).ToList();
            if (attributes.Count == 0)
            {
                combinations = [];
            }

            if (combinations.Count > MaxVariants)
            {
                return InventoryResult.Fail("variant.too_many", $"That makes {combinations.Count} combinations; the limit is {MaxVariants}.");
            }

            var existingAttributes = await db.Set<VariantAttributeDef>().Where(a => a.ProductId == productId && !a.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
            existingAttributes.ForEach(a => db.Remove(a));
            for (var i = 0; i < attributes.Count; i++)
            {
                db.Add(new VariantAttributeDef(productId, attributes[i].Name, i) { Values = string.Join('\n', attributes[i].Values) });
            }

            var variants = await db.Set<Variant>().Where(v => v.ProductId == productId && !v.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
            var usedCodes = await db.Set<Variant>().Where(v => v.ProductId != productId).Select(v => v.Code).ToListAsync(ct).ConfigureAwait(false);
            for (var i = 0; i < combinations.Count; i++)
            {
                var label = combinations[i];
                var edit = r.Variants.FirstOrDefault(v => string.Equals(v.Label, label, StringComparison.OrdinalIgnoreCase));
                var variant = variants.FirstOrDefault(v => string.Equals(v.Label, label, StringComparison.OrdinalIgnoreCase));
                if (variant is null)
                {
                    variant = new Variant(productId, $"{product.Code}-{i + 1}", label);
                    db.Add(variant);
                    variants.Add(variant);
                }

                if (edit is not null)
                {
                    if (!string.IsNullOrWhiteSpace(edit.Code))
                    {
                        variant.Code = edit.Code.Trim().ToUpperInvariant();
                    }

                    if (edit.SalePrice is < 0 || edit.CostPrice is < 0)
                    {
                        return InventoryResult.Fail("product.price", "Prices can't be negative.");
                    }

                    variant.SalePrice = edit.SalePrice;
                    variant.CostPrice = edit.CostPrice;
                    variant.IsActive = edit.IsActive;
                }
                else
                {
                    variant.IsActive = true;
                }

                variant.Sort = i;
            }

            foreach (var gone in variants.Where(v => !combinations.Contains(v.Label, StringComparer.OrdinalIgnoreCase)))
            {
                gone.IsActive = false;
            }

            var codes = variants.Select(v => v.Code).ToList();
            if (codes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != codes.Count || codes.Any(c => usedCodes.Contains(c)))
            {
                return InventoryResult.Fail("variant.code_taken", "Two variants have the same code.");
            }

            return InventoryResult.Ok(productId);
        }, ct);
    }

    // ---- options ------------------------------------------------------------------------------

    public Task<InventoryResult> SaveOptionsAsync(Guid productId, SaveOptionsRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        return InventoryTransaction.RunAsync(db, async () =>
        {
            if (!await db.Set<Product>().AnyAsync(p => p.Id == productId && !p.IsDeleted, ct).ConfigureAwait(false))
            {
                return InventoryResult.Fail("product.not_found", "Product not found.");
            }

            foreach (var g in r.Groups)
            {
                if (string.IsNullOrWhiteSpace(g.Name) || g.MinChoices < 0 || g.MaxChoices < 0 || (g.MaxChoices > 0 && g.MinChoices > g.MaxChoices) || g.Choices.Count == 0)
                {
                    return InventoryResult.Fail("option.group", "Each option group needs a name, choices, and a minimum not above the maximum.");
                }

                foreach (var c in g.Choices)
                {
                    var error = await CheckPartAsync(productId, c.ProductId, c.Qty, c.UnitId, ct).ConfigureAwait(false);
                    if (error is not null)
                    {
                        return error;
                    }

                    if (c.Price is < 0)
                    {
                        return InventoryResult.Fail("product.price", "Prices can't be negative.");
                    }
                }
            }

            // Replace the groups (choices are referenced by id from sales only when sold, and old ones stay soft-deleted).
            var oldGroups = await db.Set<OptionGroup>().Where(g => g.ProductId == productId && !g.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
            var oldIds = oldGroups.Select(g => g.Id).ToList();
            var oldChoices = await db.Set<OptionChoice>().Where(c => oldIds.Contains(c.GroupId) && !c.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
            foreach (var g in r.Groups.Select((g, i) => (g, i)))
            {
                var group = oldGroups.FirstOrDefault(o => o.Id == g.g.Id) ?? new OptionGroup(productId, g.g.Name);
                if (!oldGroups.Contains(group))
                {
                    db.Add(group);
                }

                group.Name = g.g.Name.Trim();
                group.Required = g.g.Required;
                group.MinChoices = g.g.MinChoices;
                group.MaxChoices = g.g.MaxChoices;
                group.Sort = g.i;
                oldGroups.Remove(group);
                foreach (var c in g.g.Choices.Select((c, i) => (c, i)))
                {
                    var choice = oldChoices.FirstOrDefault(o => o.Id == c.c.Id && o.GroupId == group.Id) ?? new OptionChoice(group.Id, c.c.ProductId, c.c.Qty, c.c.UnitId);
                    if (!oldChoices.Contains(choice))
                    {
                        db.Add(choice);
                    }

                    choice.OptionProductId = c.c.ProductId;
                    choice.OptionVariantId = c.c.VariantId ?? Guid.Empty;
                    choice.Qty = c.c.Qty;
                    choice.UnitId = c.c.UnitId;
                    choice.Price = c.c.Price;
                    choice.Sort = c.i;
                    oldChoices.Remove(choice);
                }
            }

            oldGroups.ForEach(g => db.Remove(g));
            oldChoices.ForEach(c => db.Remove(c));
            return InventoryResult.Ok(productId);
        }, ct);
    }

    // ---- kit ----------------------------------------------------------------------------------

    public Task<InventoryResult> SaveKitAsync(Guid productId, SaveKitRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        return InventoryTransaction.RunAsync(db, async () =>
        {
            var product = await db.Set<Product>().FirstOrDefaultAsync(p => p.Id == productId && !p.IsDeleted, ct).ConfigureAwait(false);
            if (product is not { Kind: ProductKind.Kit })
            {
                return InventoryResult.Fail("kit.kind", "Only kits have components.");
            }

            foreach (var c in r.Components)
            {
                var error = await CheckPartAsync(productId, c.ProductId, c.Qty, c.UnitId, ct).ConfigureAwait(false);
                if (error is not null)
                {
                    return error;
                }
            }

            var old = await db.Set<KitComponent>().Where(k => k.KitProductId == productId && !k.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
            old.ForEach(k => db.Remove(k));
            foreach (var c in r.Components.Select((c, i) => (c, i)))
            {
                db.Add(new KitComponent(productId, c.c.ProductId, c.c.Qty, c.c.UnitId) { ComponentVariantId = c.c.VariantId ?? Guid.Empty, Sort = c.i });
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return await CheckResolvesAsync(product, ct).ConfigureAwait(false);
        }, ct);
    }

    // ---- recipes ------------------------------------------------------------------------------

    /// <summary>Saves the draft recipe of the product / variant; when the latest is approved, a new version starts.</summary>
    public Task<InventoryResult> SaveRecipeAsync(Guid productId, SaveRecipeRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        return InventoryTransaction.RunAsync(db, async () =>
        {
            var product = await db.Set<Product>().FirstOrDefaultAsync(p => p.Id == productId && !p.IsDeleted, ct).ConfigureAwait(false);
            if (product is null || product.Kind is ProductKind.Kit or ProductKind.Service)
            {
                return InventoryResult.Fail("recipe.kind", "Kits and services don't have recipes.");
            }

            if (r.YieldQty <= 0 || await units.ToBaseAsync(productId, r.YieldUnitId, r.YieldQty, ct).ConfigureAwait(false) is null)
            {
                return InventoryResult.Fail("recipe.yield", "Enter what the recipe makes, in a unit of the product.");
            }

            if (r.Lines.Count == 0)
            {
                return InventoryResult.Fail("recipe.lines", "Add the ingredients.");
            }

            foreach (var line in r.Lines)
            {
                var error = await CheckPartAsync(productId, line.ProductId, line.Qty, line.UnitId, ct).ConfigureAwait(false);
                if (error is not null)
                {
                    return error;
                }

                if (line.LossPct is < 0 or >= 100)
                {
                    return InventoryResult.Fail("recipe.loss", "The loss must be between 0 and 99 %.");
                }

                foreach (var alt in line.Alternatives)
                {
                    var altError = await CheckPartAsync(productId, alt.ProductId, alt.Qty, alt.UnitId, ct).ConfigureAwait(false);
                    if (altError is not null)
                    {
                        return altError;
                    }
                }
            }

            var variantId = r.VariantId ?? Guid.Empty;
            var latest = await db.Set<Recipe>().Where(x => x.ProductId == productId && x.VariantId == variantId && !x.IsDeleted)
                .OrderByDescending(x => x.RecipeVersion).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            Recipe recipe;
            if (latest is { Status: RecipeStatus.Draft })
            {
                recipe = latest;
                var oldLines = await db.Set<RecipeLine>().Where(l => l.RecipeId == recipe.Id && !l.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
                var oldLineIds = oldLines.Select(l => l.Id).ToList();
                (await db.Set<RecipeAlternative>().Where(a => oldLineIds.Contains(a.RecipeLineId) && !a.IsDeleted).ToListAsync(ct).ConfigureAwait(false)).ForEach(a => db.Remove(a));
                oldLines.ForEach(l => db.Remove(l));
            }
            else
            {
                recipe = new Recipe(productId, variantId, (latest?.RecipeVersion ?? 0) + 1, r.YieldQty, r.YieldUnitId);
                db.Add(recipe);
            }

            recipe.YieldQty = r.YieldQty;
            recipe.YieldUnitId = r.YieldUnitId;
            recipe.Note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim();
            foreach (var line in r.Lines.Select((l, i) => (l, i)))
            {
                var row = new RecipeLine(recipe.Id, line.l.ProductId, line.l.Qty, line.l.UnitId) { IngredientVariantId = line.l.VariantId ?? Guid.Empty, LossPct = line.l.LossPct, Sort = line.i };
                db.Add(row);
                foreach (var alt in line.l.Alternatives.Select((a, j) => (a, j)))
                {
                    db.Add(new RecipeAlternative(row.Id, alt.a.ProductId, alt.a.Qty, alt.a.UnitId) { Sort = alt.j });
                }
            }

            return InventoryResult.Ok(recipe.Id);
        }, ct);
    }

    /// <summary>Approves a draft: it becomes the recipe sales use; the previous approved one is retired.</summary>
    public Task<InventoryResult> ApproveRecipeAsync(Guid recipeId, CancellationToken ct = default) => InventoryTransaction.RunAsync(db, async () =>
    {
        var recipe = await db.Set<Recipe>().FirstOrDefaultAsync(x => x.Id == recipeId && !x.IsDeleted, ct).ConfigureAwait(false);
        if (recipe is not { Status: RecipeStatus.Draft })
        {
            return InventoryResult.Fail("recipe.status", "Only a draft recipe can be approved.");
        }

        var current = await db.Set<Recipe>().Where(x => x.ProductId == recipe.ProductId && x.VariantId == recipe.VariantId && x.Status == RecipeStatus.Approved)
            .ToListAsync(ct).ConfigureAwait(false);
        current.ForEach(x => x.Status = RecipeStatus.Retired);
        recipe.Status = RecipeStatus.Approved;
        recipe.ApprovedBy = actor.UserId;
        recipe.ApprovedAtUtc = clock.UtcNow.UtcDateTime;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var product = await db.Set<Product>().FirstAsync(p => p.Id == recipe.ProductId, ct).ConfigureAwait(false);
        return await CheckResolvesAsync(product, ct).ConfigureAwait(false) is { Success: false } broken ? broken : InventoryResult.Ok(recipe.Id);
    }, ct);

    // ---- helpers ------------------------------------------------------------------------------

    /// <summary>A part (option, component, ingredient) must exist, not be the product itself, and have a convertible unit.</summary>
    private async Task<InventoryResult?> CheckPartAsync(Guid ownerId, Guid partId, decimal qty, Guid unitId, CancellationToken ct)
    {
        if (partId == ownerId)
        {
            return InventoryResult.Fail("resolve.cycle", "A product can't contain itself.");
        }

        var part = await db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == partId && !p.IsDeleted, ct).ConfigureAwait(false);
        if (part is null || qty <= 0)
        {
            return InventoryResult.Fail("composition.part", "Choose the product and a quantity above zero.");
        }

        return await units.ToBaseAsync(partId, unitId, qty, ct).ConfigureAwait(false) is null
            ? InventoryResult.Fail("document.unit", $"{part.Name}: this unit can't be converted to its stock unit.")
            : null;
    }

    /// <summary>After saving a kit or approving a recipe, one unit must resolve (catches loops through other products).</summary>
    private async Task<InventoryResult> CheckResolvesAsync(Product product, CancellationToken ct)
    {
        var variant = await db.Set<Variant>().Where(v => v.ProductId == product.Id && v.IsActive).Select(v => (Guid?)v.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var groups = await db.Set<OptionGroup>().Where(g => g.ProductId == product.Id && !g.IsDeleted && (g.Required || g.MinChoices > 0)).AnyAsync(ct).ConfigureAwait(false);
        if (groups)
        {
            return InventoryResult.Ok(product.Id); // can't test without choosing options; the cycle check runs at sale time
        }

        var resolved = await resolver.ResolveAsync(new SaleLineRequest(product.Id, variant, 1), ct).ConfigureAwait(false);
        return resolved.Success || resolved.ErrorCode is "resolve.recipe" ? InventoryResult.Ok(product.Id) : InventoryResult.Fail(resolved.ErrorCode!, resolved.ErrorMessage!);
    }

    private static List<string> SplitValues(string values) => values.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static Guid? NullIfEmpty(Guid id) => id == Guid.Empty ? null : id;
}
