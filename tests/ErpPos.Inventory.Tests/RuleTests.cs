using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Tests;

/// <summary>Stock rules, low-stock alerts and zone source warehouses (PRODUCTS-INVENTORY §3.5, §3.7).</summary>
public sealed class RuleTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 11, 27);
    private readonly ErpPosDbContext _db;
    private readonly LowStockMonitor _monitor;
    private readonly StockDocumentService _docs;
    private readonly StockRuleService _rules;
    private readonly Guid _branch = Guid.NewGuid();
    private readonly Warehouse _store;
    private readonly Warehouse _kitchen;
    private readonly Warehouse _bar;
    private readonly Unit _un;

    public RuleTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new InventoryModel()]);
        _un = new Unit("Unit", "un", UnitKind.Count, 0);
        _store = new Warehouse("B01-A", "Store", _branch, WarehouseKind.Store) { Sort = 1 };
        _kitchen = new Warehouse("B01-K", "Kitchen", _branch, WarehouseKind.Kitchen) { Sort = 2 };
        _bar = new Warehouse("B01-B", "Bar", _branch, WarehouseKind.Bar) { Sort = 3 };
        _db.AddRange(_un, _store, _kitchen, _bar);
        _db.SaveChanges();
        _monitor = new LowStockMonitor(_db);
        var stock = new StockService(_db, new SystemClock(), new SystemActor(), _monitor);
        _docs = new StockDocumentService(_db, stock, new UnitConverter(_db), new FakeNumbering(), new SystemActor());
        _rules = new StockRuleService(_db);
    }

    public void Dispose() => _db.Dispose();

    private Product NewProduct(string name, ProductionZone zone = ProductionZone.None)
    {
        var p = new Product(ProductKind.StockItem, name.ToUpperInvariant().Replace(' ', '-'), name, _un.Id) { ProductionZone = zone };
        _db.Add(p);
        _db.SaveChanges();
        return p;
    }

    private async Task Receive(Product p, decimal qty, Warehouse? w = null) =>
        Assert.True((await _docs.CreateReceiptAsync(new CreateReceiptRequest((w ?? _store).Id, Today, 1, null, [new StockDocLine(p.Id, qty, _un.Id, 10, null, null, null)]))).Success);

    private Task<InventoryResult> Lose(Product p, decimal qty) =>
        _docs.CreateAdjustmentAsync(new CreateAdjustmentRequest(_store.Id, Today, 0, "Partido", null, [new StockDocLine(p.Id, qty, _un.Id, null, null, null, null)]), null);

    [Fact]
    public void AWarehouseRuleBeatsTheAllWarehousesRule()
    {
        var p = Guid.NewGuid();
        var v = Guid.NewGuid();
        var all = new StockRule(p, Guid.Empty, Guid.Empty) { MinQty = 5 };
        var store = new StockRule(p, Guid.Empty, _store.Id) { MinQty = 20 };
        var variant = new StockRule(p, v, Guid.Empty) { MinQty = 8 };

        Assert.Same(store, StockRuleService.Effective([all, store, variant], _store.Id, v));
        Assert.Same(variant, StockRuleService.Effective([all, store, variant], _kitchen.Id, v));
        Assert.Same(all, StockRuleService.Effective([all, store, variant], _kitchen.Id, Guid.Empty));
    }

    [Fact]
    public async Task RulesAreValidated()
    {
        var p = NewProduct("Coca Cola");

        Assert.Equal("rule.qty", (await _rules.SaveAsync(p.Id, new SaveStockRulesRequest([new StockRuleDto(null, null, 10, 5, null)]))).ErrorCode);
        Assert.Equal("rule.duplicate", (await _rules.SaveAsync(p.Id, new SaveStockRulesRequest(
            [new StockRuleDto(null, _store.Id, 1, null, null), new StockRuleDto(null, _store.Id, 2, null, null)]))).ErrorCode);
        Assert.True((await _rules.SaveAsync(p.Id, new SaveStockRulesRequest([new StockRuleDto(null, null, 2.5m, 10, null)]))).Success);
        Assert.Equal(2.5m, Assert.Single(await _rules.GetAsync(p.Id)).MinQty);
    }

    [Fact]
    public async Task LowStockListsProductsBelowTheirMinimumWithASuggestedQuantity()
    {
        var cola = NewProduct("Coca Cola");
        var water = NewProduct("Water");
        var juice = NewProduct("Juice");
        await Receive(cola, 4);
        await Receive(water, 50);
        await _rules.SaveAsync(cola.Id, new SaveStockRulesRequest([new StockRuleDto(null, null, 10, 24, null)]));
        await _rules.SaveAsync(water.Id, new SaveStockRulesRequest([new StockRuleDto(null, null, 10, null, null)]));
        await _rules.SaveAsync(juice.Id, new SaveStockRulesRequest([new StockRuleDto(null, _kitchen.Id, 3, null, 12)]));

        var rows = await _rules.LowStockAsync([_store.Id, _kitchen.Id, _bar.Id]);

        // Cola: 4 < 10 in the store, fill up to 24. Juice: never received in the kitchen, fixed reorder 12.
        // Nothing for the bar: an all-warehouses rule only counts where the product is stocked.
        Assert.Equal(2, rows.Count);
        Assert.Equal(20, rows.Single(r => r.ProductId == cola.Id).SuggestedQty);
        Assert.Equal(12, rows.Single(r => r.ProductId == juice.Id && r.WarehouseId == _kitchen.Id).SuggestedQty);
    }

    [Fact]
    public async Task GoingBelowTheMinimumAlertsOnceAndRolledBackPostingsDoNot()
    {
        var cola = NewProduct("Coca Cola");
        await Receive(cola, 12);
        await _monitor.FlushAsync();
        await _rules.SaveAsync(cola.Id, new SaveStockRulesRequest([new StockRuleDto(null, _store.Id, 10, null, null)]));

        Assert.True((await Lose(cola, 1)).Success);
        Assert.Empty(await _monitor.FlushAsync()); // 11: still above

        Assert.True((await Lose(cola, 3)).Success);
        Assert.Single(await _monitor.FlushAsync()); // 8: crossed below 10

        Assert.True((await Lose(cola, 1)).Success);
        Assert.Empty(await _monitor.FlushAsync()); // 7: was already below

        Assert.False((await Lose(cola, 100)).Success);
        Assert.Empty(await _monitor.FlushAsync()); // refused: nothing changed
    }

    [Fact]
    public async Task ZoneSourcesMustBeSellingWarehousesOfTheBranch()
    {
        var other = new Warehouse("B02-A", "Other branch", Guid.NewGuid(), WarehouseKind.Store);
        _db.Add(other);
        await _db.SaveChangesAsync();

        Assert.Equal("zone.warehouse", (await _rules.SaveZoneSourcesAsync(new ZoneSourcesDto(_branch, other.Id, null))).ErrorCode);
        Assert.True((await _rules.SaveZoneSourcesAsync(new ZoneSourcesDto(_branch, _kitchen.Id, _bar.Id))).Success);
        var saved = Assert.Single(await _rules.ZoneSourcesAsync());
        Assert.Equal((_kitchen.Id, _bar.Id), (saved.KitchenWarehouseId, saved.BarWarehouseId));
    }

    [Fact]
    public async Task CandidatesStartWithTheZoneSourceThenTheUsersDefault()
    {
        await _rules.SaveZoneSourcesAsync(new ZoneSourcesDto(_branch, _kitchen.Id, _bar.Id));
        var beer = NewProduct("Beer", ProductionZone.Bar);
        var soap = NewProduct("Soap");
        Guid[] all = [_store.Id, _kitchen.Id, _bar.Id];

        Assert.Equal([_bar.Id, _store.Id, _kitchen.Id], await _rules.OrderCandidatesAsync(beer.Id, _branch, all, userDefault: _store.Id));
        Assert.Equal([_kitchen.Id, _store.Id, _bar.Id], await _rules.OrderCandidatesAsync(soap.Id, _branch, all, userDefault: _kitchen.Id));
    }

    private sealed class FakeNumbering : IDocumentNumbering
    {
        private int _next;

        public Task<string> NextAsync(string documentType, DateOnly businessDate, Guid? tillId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult($"NO-{++_next}");
    }
}
