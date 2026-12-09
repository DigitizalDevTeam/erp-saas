using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Tests;

public sealed class MasterDataTests : IDisposable
{
    private static readonly Guid Maputo = Guid.NewGuid();
    private static readonly Guid Beira = Guid.NewGuid();
    private static readonly Guid Iva = Guid.NewGuid();

    private readonly ErpPosDbContext _db;
    private readonly InventorySetupService _setup;
    private readonly ProductService _products;

    public MasterDataTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new InventoryModel()]);
        _setup = new InventorySetupService(_db, new FakeBranches());
        _products = new ProductService(_db, new FakeNumbering(), new FakeTaxes(), new SystemClock());
        _setup.EnsureDefaultsAsync().GetAwaiter().GetResult();
    }

    public void Dispose() => _db.Dispose();

    private Guid UnitId(string symbol) => _db.Set<Unit>().Single(u => u.Symbol == symbol).Id;

    private SaveProductRequest Product(string name = "Coca-Cola 330ml", ProductKind kind = ProductKind.StockItem, string unit = "un") =>
        new((int)kind, null, name, null, null, null, UnitId(unit), null, null, 50m, true, 30m, [Iva], true, null,
            TrackStock: true, AllowNegative: false, Tracking: 0, LotPolicy: 0, null, 0, null, 0, null, true,
            [new BarcodeDto(null, "6001234500011", UnitId(unit), 1)]);

    [Fact]
    public async Task DefaultsGiveUnitsAndOneStorePerBranchPlusTransit()
    {
        await _setup.EnsureDefaultsAsync(); // running twice changes nothing

        Assert.Contains(await _setup.ListUnitsAsync(), u => u.Symbol == "kg" && u.Decimals == 3);
        var warehouses = await _setup.ListWarehousesAsync(includeTransit: true);
        Assert.Equal(3, warehouses.Count);
        Assert.Single(warehouses, w => w.BranchId == Maputo);
        Assert.Single(warehouses, w => w.Kind == (int)WarehouseKind.Transit && w.BranchId == null);
        Assert.Equal(2, (await _setup.ListWarehousesAsync()).Count); // transit is hidden from normal lists
    }

    [Fact]
    public async Task NewProductGetsTheNextCodeTaxAndBarcode()
    {
        var result = await _products.SaveAsync(null, Product());

        Assert.True(result.Success, result.ErrorMessage);
        var p = await _products.GetAsync(result.Id!.Value);
        Assert.Equal("P00001", p!.Code);
        Assert.Equal([Iva], p.TaxCodeIds);
        Assert.Equal("6001234500011", Assert.Single(p.Barcodes).Value);
        Assert.Equal(p.Id, (await _products.FindByBarcodeAsync("6001234500011"))!.Id);
    }

    [Fact]
    public async Task ABarcodeBelongsToOneProductOnly()
    {
        await _products.SaveAsync(null, Product());

        var second = await _products.SaveAsync(null, Product("Fanta 330ml"));

        Assert.Equal("barcode.taken", second.ErrorCode);
    }

    [Fact]
    public async Task KitsDishesAndServicesNeverKeepTheirOwnStock()
    {
        foreach (var kind in new[] { ProductKind.Kit, ProductKind.Composite, ProductKind.Service })
        {
            var id = (await _products.SaveAsync(null, Product($"Item {kind}", kind) with { Barcodes = [] })).Id!.Value;
            var p = await _products.GetAsync(id);
            Assert.False(p!.TrackStock);
            Assert.Equal(0, p.Tracking);
        }
    }

    [Fact]
    public async Task SerialNumbersNeedAWholeUnit()
    {
        var result = await _products.SaveAsync(null, Product("Arroz", unit: "kg") with { Tracking = (int)StockTracking.Serial, Barcodes = [] });

        Assert.Equal("product.serial_unit", result.ErrorCode);
    }

    [Fact]
    public async Task ASaleUnitNeedsAConversion()
    {
        var withoutConversion = await _products.SaveAsync(null, Product("Água 1.5L") with { SaleUnitId = UnitId("cx"), Barcodes = [] });
        Assert.Equal("product.unit_conversion", withoutConversion.ErrorCode);

        await _setup.SaveConversionAsync(null, new SaveUnitConversionRequest(null, UnitId("cx"), UnitId("un"), 12));
        var withConversion = await _products.SaveAsync(null, Product("Água 1.5L") with { SaleUnitId = UnitId("cx"), Barcodes = [] });
        Assert.True(withConversion.Success, withConversion.ErrorMessage);
    }

    [Fact]
    public async Task UnknownTaxesAreRefused()
    {
        var result = await _products.SaveAsync(null, Product() with { TaxCodeIds = [Guid.NewGuid()] });

        Assert.Equal("product.tax", result.ErrorCode);
    }

    [Fact]
    public async Task CategoriesCantContainThemselves()
    {
        var drinks = (await _setup.SaveCategoryAsync(null, new SaveCategoryRequest(null, "Bebidas", true, 2, null, 0, true))).Id!.Value;
        var soft = (await _setup.SaveCategoryAsync(null, new SaveCategoryRequest(drinks, "Refrigerantes", true, 2, null, 0, true))).Id!.Value;

        var cycle = await _setup.SaveCategoryAsync(drinks, new SaveCategoryRequest(soft, "Bebidas", true, 2, null, 0, true));

        Assert.Equal("category.cycle", cycle.ErrorCode);
        Assert.Equal("Bebidas › Refrigerantes", (await _setup.ListCategoriesAsync()).Single(c => c.Id == soft).Path);
    }

    [Fact]
    public async Task UsersGetOnlyTheirWarehousesAndOneDefaultPerBranch()
    {
        var all = await _setup.ListWarehousesAsync();
        var maputo = all.Single(w => w.BranchId == Maputo).Id;
        var kitchen = (await _setup.SaveWarehouseAsync(null, new SaveWarehouseRequest("B01-K", "Cozinha", Maputo, 1, null, true, null, 1, true))).Id!.Value;
        var user = Guid.NewGuid();

        var twoDefaults = await _setup.SaveUserWarehousesAsync(user, new SaveUserWarehousesRequest(
        [
            new UserWarehouseDto(maputo, string.Empty, null, true, true, true, true),
            new UserWarehouseDto(kitchen, string.Empty, null, true, true, true, true),
        ]));
        Assert.Equal("access.default", twoDefaults.ErrorCode);

        await _setup.SaveUserWarehousesAsync(user, new SaveUserWarehousesRequest([new UserWarehouseDto(maputo, string.Empty, null, true, true, true, true)]));
        Assert.Single(await _setup.WarehousesForUserAsync(user, isAdmin: false));
        Assert.Equal(3, (await _setup.WarehousesForUserAsync(user, isAdmin: true)).Count);
        Assert.Empty(await _setup.WarehousesForUserAsync(Guid.NewGuid(), isAdmin: false)); // no rows = no access (fixes P14)
    }

    [Fact]
    public async Task TheTransitWarehouseCantBeEditedOrAssigned()
    {
        var transit = (await _setup.ListWarehousesAsync(includeTransit: true)).Single(w => w.Kind == (int)WarehouseKind.Transit).Id;

        var edit = await _setup.SaveWarehouseAsync(transit, new SaveWarehouseRequest("TRANSIT", "x", null, 0, null, true, null, 0, true));
        var assign = await _setup.SaveUserWarehousesAsync(Guid.NewGuid(), new SaveUserWarehousesRequest([new UserWarehouseDto(transit, string.Empty, null, true, true, true, true)]));

        Assert.Equal("warehouse.kind", edit.ErrorCode);
        Assert.Equal("access.warehouse", assign.ErrorCode);
    }

    private sealed class FakeNumbering : IDocumentNumbering
    {
        private int _next;

        public Task<string> NextAsync(string documentType, DateOnly businessDate, Guid? tillId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult($"P{++_next:00000}");
    }

    private sealed class FakeBranches : IBranchDirectory
    {
        public Task<IReadOnlyList<BranchSummary>> ListActiveAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BranchSummary>>([new BranchSummary(Maputo, "B01", "Maputo", true, true), new BranchSummary(Beira, "B02", "Beira", true, false)]);
    }

    private sealed class FakeTaxes : ITaxDirectory
    {
        public Task<IReadOnlyList<TaxDto>> ListActiveAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TaxDto>>([new TaxDto(Iva, "IVA16", "IVA 16%", 16, 2, true)]);
    }
}
