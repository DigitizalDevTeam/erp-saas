using System.Text.Json;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Platform.Data.Platform;
using ErpPos.Sales.Domain;
using ErpPos.Sales.Infrastructure;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Sales.Tests;

/// <summary>
/// ERP SaaS rows (api/pos-sync/v1) → local Inventory and Sales records, as the Hub's pull does:
/// catalogue, variants, kits, recipes, floor with layout, customers, tombstones, removals and stock.
/// </summary>
public sealed class CloudImportTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly ErpPosDbContext _db;
    private readonly CloudImportContext _context;
    private readonly Guid _branch = Guid.NewGuid();

    public CloudImportTests()
    {
        var name = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<ErpPos.Settings.Contracts.IDocumentNumbering, FakeNumbering>();
        services.AddSingleton<ErpPos.Settings.Contracts.ITaxDirectory>(new Vat16(Guid.NewGuid()));
        services.AddScoped<ICurrentActor, SystemActor>();
        services.AddSingleton<IModuleModel, PlatformModel>();
        services.AddInventoryModule();
        services.AddSalesModule();
        services.AddScoped(sp => new ErpPosDbContext(
            new DbContextOptionsBuilder<ErpPosDbContext>().UseInMemoryDatabase(name).Options,
            [new PlatformModel(), new InventoryModel(), new SalesModel(), new TreasuryModel()]));
        _services = services.BuildServiceProvider();
        _db = _services.GetRequiredService<ErpPosDbContext>();

        // The branch comes from the Settings module (not in this test): its cloud id 10 is mapped already.
        _db.Add(new CloudMapEntry("branches", 10, _branch));
        _db.Add(new PosSettings());
        _db.SaveChanges();
        _context = new CloudImportContext(_db, Guid.Empty);
    }

    public void Dispose() => _services.Dispose();

    private static List<JsonElement> Rows(string json) => JsonDocument.Parse(json).RootElement.EnumerateArray().Select(e => e.Clone()).ToList();

    private async Task Import(string entity, string json)
    {
        var importer = _services.GetServices<ICloudImporter>().Single(i => i.Entity == entity);
        await importer.ImportAsync(Rows(json), _context, default);
        await _db.SaveChangesAsync();
    }

    private async Task<T> Local<T>(string entity, long cloudId) where T : Entity =>
        await _db.Set<T>().SingleAsync(x => x.Id == _db.Set<CloudMapEntry>().Single(m => m.Entity == entity && m.CloudId == cloudId).LocalId);

    private async Task ImportCatalogue()
    {
        await Import("warehouses", """[{"id":5,"branch_id":10,"name":"Store Baixa"}]""");
        await Import("units", """[{"id":1,"name":"kg"},{"id":2,"name":"pc"}]""");
        await Import("categories", """
            [{"id":3,"name":"Drinks","type":"product & service","parent_id":null,"print_zone":"bar","show_on_pos":1},
             {"id":4,"name":"Rent","type":"expense","parent_id":null}]
            """);
        await Import("products", """
            [{"id":100,"name":"Coca Cola","sku":"5449000000996","type":"product","category_id":3,"unit_id":2,"sale_price":"60.00","purchase_price":"35","sale_price_type":"inclusive","show_on_pos":1,"affect_stock":1,"print_zone":"bar"},
             {"id":101,"name":"Beef","type":"ingredient","unit_id":1,"sale_price":0,"purchase_price":"400","affect_stock":1},
             {"id":102,"name":"Burger","type":"product","unit_id":2,"sale_price":"350","print_zone":"kitchen","preparation_time":12},
             {"id":103,"name":"Menu","type":"product","unit_id":2,"sale_price":"390"},
             {"id":104,"name":"Old dish","type":"product","unit_id":2,"sale_price":"1","deleted_at":"2026-12-01 10:00:00"}]
            """);
        await Import("product_variants", """[{"id":7,"product_service_id":100,"size":"500 ml","color":null,"sale_price":"80","sort_order":1}]""");
        await Import("product_kit_items", """[{"id":8,"kit_product_id":103,"component_product_id":102,"quantity":1},{"id":9,"kit_product_id":103,"component_product_id":100,"quantity":1}]""");
        await Import("product_recipes", """[{"id":11,"product_id":102,"ingredient_product_id":101,"quantity":"0.15","loss_percent":"10","unit_id":1,"version":1}]""");
    }

    [Fact]
    public async Task TheCatalogueArrivesWithItsKindsPricesAndCompositions()
    {
        await ImportCatalogue();

        var cola = await Local<Product>("products", 100);
        Assert.Equal(("Coca Cola", 60m, 35m, true, ProductionZone.Bar), (cola.Name, cola.SalePrice, cola.CostPrice, cola.PriceIncludesTax, cola.ProductionZone));
        Assert.Equal((await Local<Category>("categories", 3)).Id, cola.CategoryId);
        Assert.True(await _db.Set<Barcode>().AnyAsync(b => b.Value == "5449000000996" && b.ProductId == cola.Id));
        Assert.False(await _db.Set<CloudMapEntry>().AnyAsync(m => m.Entity == "categories" && m.CloudId == 4)); // expense category ignored

        Assert.Equal(ProductKind.Ingredient, (await Local<Product>("products", 101)).Kind);
        var burger = await Local<Product>("products", 102);
        Assert.Equal((ProductKind.Composite, 12), (burger.Kind, burger.PrepMinutes));
        var line = await _db.Set<RecipeLine>().SingleAsync();
        Assert.Equal(0.165m, line.Qty); // 0.15 + 10 % loss
        Assert.Equal(ProductKind.Kit, (await Local<Product>("products", 103)).Kind);
        Assert.Equal(2, await _db.Set<KitComponent>().CountAsync());
        Assert.Equal(("500 ml", 80m), ((await Local<Variant>("product_variants", 7)).Label, (await Local<Variant>("product_variants", 7)).SalePrice!.Value));

        // A product deleted in ERP SaaS (tombstone) never shows on the POS.
        Assert.False(await _db.Set<CloudMapEntry>().AnyAsync(m => m.Entity == "products" && m.CloudId == 104));

        // Sent again (next /changes page): updated in place, no duplicates.
        await Import("products", """[{"id":100,"name":"Coca-Cola","sku":"5449000000996","type":"product","unit_id":2,"sale_price":"65"}]""");
        Assert.Equal(("Coca-Cola", 65m), ((await Local<Product>("products", 100)).Name, (await Local<Product>("products", 100)).SalePrice));
        Assert.Equal(4, await _db.Set<Product>().CountAsync(p => p.Code != null)); // 100–103; the tombstone was never created
    }

    [Fact]
    public async Task TheWarehouseMadeAtSetupBecomesTheFirstCloudWarehouseOfItsBranch()
    {
        var setup = new Warehouse("LOJA", "Loja", _branch, WarehouseKind.Store) { AllowSales = true };
        _db.Add(setup);
        await _db.SaveChangesAsync();

        await Import("warehouses", """[{"id":5,"branch_id":10,"name":"Store Baixa"},{"id":6,"branch_id":10,"name":"Back store"}]""");

        Assert.Equal(setup.Id, (await Local<Warehouse>("warehouses", 5)).Id); // the till keeps selling from it
        Assert.Equal("Store Baixa", setup.Name);
        Assert.NotEqual(setup.Id, (await Local<Warehouse>("warehouses", 6)).Id);
    }

    [Fact]
    public async Task FloorTablesAndCustomersArriveAndRemovalsSwitchThemOff()
    {
        await Import("pos_areas", """[{"id":20,"branch_id":10,"name":"Terrace","sort_order":1,"layout":"{\"version\":1,\"elements\":[{\"type\":\"table-round-4\",\"table_id\":30,\"x\":120,\"y\":80,\"w\":80,\"h\":80}]}"}]""");
        await Import("pos_tables", """[{"id":30,"area_id":20,"branch_id":10,"name":"T1","capacity":4},{"id":31,"area_id":20,"branch_id":10,"name":"T2","capacity":2}]""");
        await Import("customers", """[{"id":40,"customer_id":"7","name":"Restaurante Sol","contact":"840000000","credit_limit":"5000","credit_terms":"15 days","is_active":1}]""");

        var t1 = await Local<DiningTable>("pos_tables", 30);
        Assert.Equal((3, 2, 2, 2, 1), (t1.PosX!.Value, t1.PosY!.Value, t1.Width, t1.Height, t1.Shape)); // 120/40, 80/40, round
        Assert.Equal(_branch, t1.BranchId);
        var sol = await Local<Customer>("customers", 40);
        Assert.Equal(("C7", 5000m, 15), (sol.Code, sol.CreditLimit, sol.CreditDays));

        var tables = _services.GetServices<ICloudImporter>().Single(i => i.Entity == "pos_tables");
        await tables.RemoveAsync([(await Local<DiningTable>("pos_tables", 31)).Id], _context, default);
        await _db.SaveChangesAsync();
        Assert.False((await Local<DiningTable>("pos_tables", 31)).IsActive);
    }

    [Fact]
    public async Task PriceLevelsReachTheirCustomersAndSpecialsShowOnTheirDayOnly()
    {
        await ImportCatalogue();
        await Import("price_levels", """[{"id":2,"name":"PVP1","type":"percentage","value":"10"},{"id":3,"name":"Staff","type":"fixed","value":"5"}]""");
        await Import("customers", """[{"id":40,"customer_id":7,"name":"Sol","price_level_id":"3,2","is_active":1}]""");
        Assert.Equal((await Local<PriceLevel>("price_levels", 3)).Id, (await Local<Customer>("customers", 40)).PriceLevelId); // first of the list
        Assert.Equal((PriceLevelKind.Percent, 10m), ((await Local<PriceLevel>("price_levels", 2)).Kind, (await Local<PriceLevel>("price_levels", 2)).Value));

        await Import("daily_specials", """
            [{"id":50,"special_date":"2026-12-08","product_id":103,"source_product_id":102,"quantity_planned":"20","selling_price":"300","status":"active","is_on_the_spot":0},
             {"id":51,"special_date":"2026-12-09","product_id":999,"selling_price":"1","status":"active"}]
            """);
        var special = await Local<DailySpecial>("daily_specials", 50);
        Assert.Equal((new DateOnly(2026, 12, 8), 300m, 20m, DailySpecialKind.FromDish), (special.Date, special.Price, special.PlannedQty, special.Kind));
        Assert.False((await Local<Product>("products", 103)).ShowOnPos); // sold through the special only
        Assert.False(await _db.Set<CloudMapEntry>().AnyAsync(m => m.Entity == "daily_specials" && m.CloudId == 51)); // product not here yet

        await Import("daily_specials", """[{"id":50,"special_date":"2026-12-08","product_id":103,"source_product_id":102,"selling_price":"300","status":"cancelled"}]""");
        Assert.Equal(DailySpecialStatus.Cancelled, (await Local<DailySpecial>("daily_specials", 50)).Status);
    }

    [Fact]
    public async Task LocalStockIsCloudStockPlusWhatWasSoldHereAndNotYetUploaded()
    {
        await ImportCatalogue();
        var cola = await Local<Product>("products", 100);
        var store = await Local<Warehouse>("warehouses", 5);
        var stock = _services.GetRequiredService<ICloudStockImporter>();
        var pairedAt = DateTime.UtcNow.AddMinutes(-5);

        await stock.ApplyAsync(Rows("""[{"warehouse_id":5,"product_id":100,"product_variant_id":null,"quantity":"24"}]"""), _context, pairedAt, new HashSet<Guid>(), default);
        await _db.SaveChangesAsync();
        Assert.Equal(24m, OnHand());

        // 3 sold here (not uploaded yet): the next stock pull still says 24 in ERP SaaS → 21 here.
        var service = _services.GetRequiredService<StockService>();
        Assert.True((await service.PostAsync(new StockPosting(MovementType.PosSale, "pos.sale", Guid.NewGuid(), DateOnly.FromDateTime(DateTime.Today),
            [new StockLine(store.Id, cola.Id, -3)]))).Success);
        await _db.SaveChangesAsync();
        await stock.ApplyAsync(Rows("""[{"warehouse_id":5,"product_id":100,"product_variant_id":null,"quantity":"24"}]"""), _context, pairedAt, new HashSet<Guid>(), default);
        await _db.SaveChangesAsync();
        Assert.Equal(21m, OnHand());

        // A delivery booked in ERP SaaS (+10) arrives on the next pull.
        await stock.ApplyAsync(Rows("""[{"warehouse_id":5,"product_id":100,"product_variant_id":null,"quantity":"34"}]"""), _context, pairedAt, new HashSet<Guid>(), default);
        await _db.SaveChangesAsync();
        Assert.Equal(31m, OnHand());

        decimal OnHand() => _db.Set<StockBalance>().Where(b => b.WarehouseId == store.Id && b.ProductId == cola.Id).Sum(b => b.QtyOnHand);
    }

    [Fact]
    public async Task TheProductCardShowsWhatTheWarehouseCanSellAsErpSaas()
    {
        await ImportCatalogue();
        var store = await Local<Warehouse>("warehouses", 5);
        var stock = _services.GetRequiredService<StockService>();
        var beef = await Local<Product>("products", 101);
        var cola = await Local<Product>("products", 100);
        Assert.True((await stock.PostAsync(new StockPosting(MovementType.AdjustmentIn, "test", Guid.NewGuid(), DateOnly.FromDateTime(DateTime.Today),
            [new StockLine(store.Id, beef.Id, 1), new StockLine(store.Id, cola.Id, 24)]))).Success);
        await _db.SaveChangesAsync();

        var catalog = await _services.GetRequiredService<IProductDirectory>().PosCatalogAsync(store.Id);
        PosProductDto Card(string name) => catalog.Products.Single(p => p.Name == name);

        Assert.Equal(24m, Card("Coca Cola").Stock);              // own stock
        Assert.Equal(6m, Card("Burger").Stock);                  // 1 kg beef ÷ 0.165 kg per serving → 6 servings
        Assert.Equal((1, 0), (Card("Burger").IngredientsCount, Card("Burger").OptionsCount));
        Assert.Equal(0m, Card("Menu").Stock);                    // kit: scarcest component's own stock, as ERP SaaS (the burger, a dish, has none)
        Assert.False(Card("Menu").AffectsStock);                 // "Does not affect stock" tag
        Assert.Equal(1, Card("Coca Cola").VariantsCount);
        Assert.Null((await _services.GetRequiredService<IProductDirectory>().PosCatalogAsync()).Products[0].Stock); // no warehouse: no figure
    }
}
