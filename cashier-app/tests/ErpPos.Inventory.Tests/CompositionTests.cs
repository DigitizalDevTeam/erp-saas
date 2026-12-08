using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Tests;

/// <summary>Variants, options, kits, recipes and the consumption resolver (PRODUCTS-INVENTORY §2.3–2.6).</summary>
public sealed class CompositionTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 11, 27);
    private readonly ErpPosDbContext _db;
    private readonly CompositionService _composition;
    private readonly ConsumptionResolver _resolver;
    private readonly StockDocumentService _docs;
    private readonly Warehouse _kitchen;
    private readonly Unit _un;
    private readonly Unit _kg;
    private readonly Unit _g;

    public CompositionTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new InventoryModel()]);
        _un = new Unit("Unit", "un", UnitKind.Count, 0);
        _kg = new Unit("Kilogram", "kg", UnitKind.Weight, 3);
        _g = new Unit("Gram", "g", UnitKind.Weight, 0);
        _kitchen = new Warehouse("B01-K", "Kitchen", Guid.NewGuid(), WarehouseKind.Kitchen);
        _db.AddRange(_un, _kg, _g, _kitchen, new UnitConversion(null, _kg.Id, _g.Id, 1000));
        _db.SaveChanges();
        var units = new UnitConverter(_db);
        _resolver = new ConsumptionResolver(_db, units);
        _composition = new CompositionService(_db, units, _resolver, new SystemActor(), new SystemClock());
        _docs = new StockDocumentService(_db, new StockService(_db, new SystemClock(), new SystemActor()), units, new FakeNumbering(), new SystemActor());
    }

    public void Dispose() => _db.Dispose();

    private Product NewProduct(string name, ProductKind kind = ProductKind.StockItem, Unit? unit = null)
    {
        var p = new Product(kind, name.ToUpperInvariant().Replace(' ', '-'), name, (unit ?? _un).Id);
        _db.Add(p);
        _db.SaveChanges();
        return p;
    }

    private static Guid Ok(InventoryResult r)
    {
        Assert.True(r.Success, r.ErrorMessage);
        return r.Id ?? Guid.Empty;
    }

    private async Task<Recipe> ApprovedRecipe(Product dish, decimal yield, params RecipeLineDto[] lines)
    {
        Ok(await _composition.SaveRecipeAsync(dish.Id, new SaveRecipeRequest(null, yield, _un.Id, null, lines)));
        var recipe = await _db.Set<Recipe>().AsNoTracking().Where(r => r.ProductId == dish.Id).OrderByDescending(r => r.RecipeVersion).FirstAsync();
        Ok(await _composition.ApproveRecipeAsync(recipe.Id));
        return recipe;
    }

    private static RecipeLineDto Line(Product p, decimal qty, Unit unit, decimal loss = 0, params RecipeAlternativeDto[] alternatives) =>
        new(null, p.Id, null, null, qty, unit.Id, loss, alternatives);

    [Fact]
    public async Task VariantsAreEveryCombinationAndRemovedOnesAreOnlyDeactivated()
    {
        var shirt = NewProduct("Shirt");
        Ok(await _composition.SaveVariantsAsync(shirt.Id, new SaveVariantsRequest(
            [new AttributeDto("Size", ["S", "M", "L"]), new AttributeDto("Colour", ["Red", "Blue"])], [])));

        var variants = await _db.Set<Variant>().AsNoTracking().Where(v => v.ProductId == shirt.Id).ToListAsync();
        Assert.Equal(6, variants.Count);
        Assert.Contains(variants, v => v.Label == "M / Blue");

        Ok(await _composition.SaveVariantsAsync(shirt.Id, new SaveVariantsRequest(
            [new AttributeDto("Size", ["S", "M"]), new AttributeDto("Colour", ["Red", "Blue"])], [])));
        variants = await _db.Set<Variant>().AsNoTracking().Where(v => v.ProductId == shirt.Id).ToListAsync();
        Assert.Equal(6, variants.Count); // kept for history
        Assert.Equal(4, variants.Count(v => v.IsActive));
    }

    [Fact]
    public async Task AProductWithVariantsMustBeSoldAsAVariant()
    {
        var shirt = NewProduct("Shirt");
        Ok(await _composition.SaveVariantsAsync(shirt.Id, new SaveVariantsRequest([new AttributeDto("Size", ["S", "M"])], [])));
        var m = await _db.Set<Variant>().AsNoTracking().SingleAsync(v => v.Label == "M");

        Assert.Equal("resolve.variant", (await _resolver.ResolveAsync(new SaleLineRequest(shirt.Id, null, 1))).ErrorCode);
        var ok = await _resolver.ResolveAsync(new SaleLineRequest(shirt.Id, m.Id, 2));
        Assert.True(ok.Success);
        Assert.Equal(m.Id, Assert.Single(ok.Consumptions).VariantId);
    }

    [Fact]
    public async Task AKitTakesItsComponentsNotItself()
    {
        var burger = NewProduct("Burger");
        var cola = NewProduct("Cola");
        var menu = NewProduct("Menu", ProductKind.Kit);
        Ok(await _composition.SaveKitAsync(menu.Id, new SaveKitRequest(
            [new KitComponentDto(burger.Id, null, null, 1, _un.Id), new KitComponentDto(cola.Id, null, null, 2, _un.Id)])));

        var r = await _resolver.ResolveAsync(new SaleLineRequest(menu.Id, null, 3));

        Assert.True(r.Success, r.ErrorMessage);
        Assert.Equal(3, r.Consumptions.Single(c => c.ProductId == burger.Id).Qty);
        Assert.Equal(6, r.Consumptions.Single(c => c.ProductId == cola.Id).Qty);
        Assert.DoesNotContain(r.Consumptions, c => c.ProductId == menu.Id);
    }

    [Fact]
    public async Task AKitThatContainsItselfIsRefused()
    {
        var a = NewProduct("Kit A", ProductKind.Kit);
        var b = NewProduct("Kit B", ProductKind.Kit);
        Ok(await _composition.SaveKitAsync(a.Id, new SaveKitRequest([new KitComponentDto(b.Id, null, null, 1, _un.Id)])));

        var r = await _composition.SaveKitAsync(b.Id, new SaveKitRequest([new KitComponentDto(a.Id, null, null, 1, _un.Id)]));

        Assert.False(r.Success);
    }

    [Fact]
    public async Task RecipesScaleByYieldAndAddTheLoss()
    {
        var flour = NewProduct("Flour", ProductKind.Ingredient, _kg);
        var bread = NewProduct("Bread", ProductKind.Composite);
        // 10 breads take 500 g of flour, with 10 % loss.
        await ApprovedRecipe(bread, 10, Line(flour, 500, _g, 10));

        var r = await _resolver.ResolveAsync(new SaleLineRequest(bread.Id, null, 2));

        Assert.True(r.Success, r.ErrorMessage);
        Assert.Equal(0.11m, Assert.Single(r.Consumptions).Qty); // 0.5 kg × 1.1 / 10 × 2
    }

    [Fact]
    public async Task ACompositeNeedsAnApprovedRecipe()
    {
        var flour = NewProduct("Flour", ProductKind.Ingredient, _kg);
        var bread = NewProduct("Bread", ProductKind.Composite);
        Ok(await _composition.SaveRecipeAsync(bread.Id, new SaveRecipeRequest(null, 1, _un.Id, null, [Line(flour, 100, _g)])));

        Assert.Equal("resolve.recipe", (await _resolver.ResolveAsync(new SaleLineRequest(bread.Id, null, 1))).ErrorCode);
    }

    [Fact]
    public async Task ChangingAnApprovedRecipeStartsANewVersion()
    {
        var flour = NewProduct("Flour", ProductKind.Ingredient, _kg);
        var bread = NewProduct("Bread", ProductKind.Composite);
        var v1 = await ApprovedRecipe(bread, 1, Line(flour, 100, _g));

        var v2 = await ApprovedRecipe(bread, 1, Line(flour, 200, _g));

        Assert.Equal(v1.RecipeVersion + 1, v2.RecipeVersion);
        Assert.Equal(RecipeStatus.Retired, (await _db.Set<Recipe>().AsNoTracking().SingleAsync(r => r.Id == v1.Id)).Status);
        Assert.Equal(0.2m, Assert.Single((await _resolver.ResolveAsync(new SaleLineRequest(bread.Id, null, 1))).Consumptions).Qty);
    }

    [Fact]
    public async Task ASubstitutionUsesTheAlternativeIngredient()
    {
        var milk = NewProduct("Milk", ProductKind.Ingredient);
        var oatMilk = NewProduct("Oat milk", ProductKind.Ingredient);
        var latte = NewProduct("Latte", ProductKind.Composite);
        await ApprovedRecipe(latte, 1, Line(milk, 1, _un, 0, new RecipeAlternativeDto(null, oatMilk.Id, null, 1, _un.Id)));
        var line = await _db.Set<RecipeLine>().AsNoTracking().SingleAsync();
        var alt = await _db.Set<RecipeAlternative>().AsNoTracking().SingleAsync();

        var r = await _resolver.ResolveAsync(new SaleLineRequest(latte.Id, null, 1, null, [new Substitution(line.Id, alt.Id)]));

        Assert.True(r.Success, r.ErrorMessage);
        Assert.Equal(oatMilk.Id, Assert.Single(r.Consumptions).ProductId);
    }

    [Fact]
    public async Task OptionsRespectTheGroupLimitsAndAddTheirStock()
    {
        var cheese = NewProduct("Cheese slice", ProductKind.Ingredient);
        var bacon = NewProduct("Bacon", ProductKind.Ingredient);
        var burger = NewProduct("Burger");
        Ok(await _composition.SaveOptionsAsync(burger.Id, new SaveOptionsRequest(
        [
            new OptionGroupDto(null, "Extras", false, 0, 1, 0,
                [new OptionChoiceDto(null, cheese.Id, null, null, 1, _un.Id, 20, 0), new OptionChoiceDto(null, bacon.Id, null, null, 2, _un.Id, 40, 1)]),
        ])));
        var choices = await _db.Set<OptionChoice>().AsNoTracking().OrderBy(c => c.Sort).ToListAsync();

        var tooMany = await _resolver.ResolveAsync(new SaleLineRequest(burger.Id, null, 1, [new ChosenOption(choices[0].Id), new ChosenOption(choices[1].Id)]));
        Assert.Equal("resolve.option_count", tooMany.ErrorCode);

        var r = await _resolver.ResolveAsync(new SaleLineRequest(burger.Id, null, 2, [new ChosenOption(choices[1].Id)]));
        Assert.True(r.Success, r.ErrorMessage);
        Assert.Equal(2, r.Consumptions.Single(c => c.ProductId == burger.Id).Qty);
        Assert.Equal(4, r.Consumptions.Single(c => c.ProductId == bacon.Id).Qty);
    }

    [Fact]
    public async Task AvailabilityNamesTheIngredientThatRunsOutFirst()
    {
        var bun = NewProduct("Bun", ProductKind.Ingredient);
        var patty = NewProduct("Patty", ProductKind.Ingredient);
        var burger = NewProduct("Burger", ProductKind.Composite);
        await ApprovedRecipe(burger, 1, Line(bun, 1, _un), Line(patty, 2, _un));
        Ok(await _docs.CreateReceiptAsync(new CreateReceiptRequest(_kitchen.Id, Today, 1, null,
            [new StockDocLine(bun.Id, 10, _un.Id, 5, null, null, null), new StockDocLine(patty.Id, 7, _un.Id, 20, null, null, null)])));

        var (resolved, list) = await _resolver.AvailabilityAsync(new SaleLineRequest(burger.Id, null, 4), [_kitchen.Id]);

        Assert.True(resolved.Success, resolved.ErrorMessage);
        var kitchen = Assert.Single(list);
        Assert.Equal(3.5m, kitchen.SellableQty);
        Assert.False(kitchen.Sufficient);
        Assert.Equal("Patty", kitchen.LimitingProduct);
    }

    private sealed class FakeNumbering : IDocumentNumbering
    {
        private int _next;

        public Task<string> NextAsync(string documentType, DateOnly businessDate, Guid? tillId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult($"NO-{++_next}");
    }
}
