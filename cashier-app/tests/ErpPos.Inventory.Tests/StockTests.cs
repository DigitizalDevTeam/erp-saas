using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Tests;

/// <summary>The stock ledger, balances, average cost, lots and serials (PRODUCTS-INVENTORY §3).</summary>
public sealed class StockTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 11, 27);
    private readonly ErpPosDbContext _db;
    private readonly StockService _stock;
    private readonly StockDocumentService _docs;
    private readonly Warehouse _store;
    private readonly Unit _un;
    private readonly Unit _box;

    public StockTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new InventoryModel()]);
        _un = new Unit("Unit", "un", UnitKind.Count, 0);
        _box = new Unit("Box", "cx", UnitKind.Count, 0);
        _store = new Warehouse("B01-A", "Store", Guid.NewGuid(), WarehouseKind.Store);
        _db.AddRange(_un, _box, _store, new UnitConversion(null, _box.Id, _un.Id, 12));
        _db.SaveChanges();
        _stock = new StockService(_db, new SystemClock(), new SystemActor());
        _docs = new StockDocumentService(_db, _stock, new UnitConverter(_db), new FakeNumbering(), new SystemActor());
    }

    public void Dispose() => _db.Dispose();

    private Product NewProduct(string name, StockTracking tracking = StockTracking.None, bool allowNegative = false, LotPolicy policy = LotPolicy.Fefo)
    {
        var p = new Product(ProductKind.StockItem, name.ToUpperInvariant().Replace(' ', '-'), name, _un.Id)
        {
            Tracking = tracking,
            AllowNegative = allowNegative,
            LotPolicy = policy,
            CostPrice = 10,
        };
        _db.Add(p);
        _db.SaveChanges();
        return p;
    }

    private Task<InventoryResult> Receive(Product p, decimal qty, decimal cost, string? lot = null, DateOnly? expiry = null, IReadOnlyList<string>? serials = null, Guid? unit = null) =>
        _docs.CreateReceiptAsync(new CreateReceiptRequest(_store.Id, Today, 1, null, [new StockDocLine(p.Id, qty, unit ?? _un.Id, cost, lot, expiry, serials)]));

    private Task<InventoryResult> Lose(Product p, decimal qty, string? lot = null, IReadOnlyList<string>? serials = null, int kind = 0) =>
        _docs.CreateAdjustmentAsync(new CreateAdjustmentRequest(_store.Id, Today, kind, "Partido", null, [new StockDocLine(p.Id, qty, _un.Id, null, lot, null, serials)]), null);

    private decimal OnHand(Product p) => _db.Set<StockBalance>().AsNoTracking().Where(b => b.ProductId == p.Id).Sum(b => b.QtyOnHand);

    private StockCost Cost(Product p) => _db.Set<StockCost>().AsNoTracking().Single(c => c.ProductId == p.Id);

    [Fact]
    public async Task ReceiptsAddStockAtAMovingAverageCost()
    {
        var p = NewProduct("Coca Cola");

        await Receive(p, 10, 30m);
        await Receive(p, 30, 34m);

        Assert.Equal(40, OnHand(p));
        Assert.Equal(33m, Cost(p).AvgCost); // (10×30 + 30×34) / 40
        Assert.Empty(await _stock.FindDifferencesAsync());
    }

    [Fact]
    public async Task ShortStockIsRefusedNeverClampedToZero()
    {
        var p = NewProduct("Coca Cola");
        await Receive(p, 2, 30m);

        var result = await Lose(p, 5);

        Assert.Equal("stock.short", result.ErrorCode);
        Assert.Contains("only 2 left in Store", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(2, OnHand(p)); // nothing moved
        Assert.Empty(_db.Set<StockAdjustment>());
    }

    [Fact]
    public async Task ProductsThatAllowNegativeGoBelowZeroVisibly()
    {
        var p = NewProduct("Pão", allowNegative: true);
        await Receive(p, 2, 5m);

        Assert.True((await Lose(p, 5)).Success);
        Assert.Equal(-3, OnHand(p));
        Assert.Empty(await _stock.FindDifferencesAsync());
    }

    [Fact]
    public async Task LotsGoOutFirstExpiryFirstAndSplitAcrossLots()
    {
        var p = NewProduct("Iogurte", StockTracking.Lot);
        await Receive(p, 5, 20m, "L-LATE", Today.AddDays(30));
        await Receive(p, 3, 20m, "L-SOON", Today.AddDays(5));

        Assert.True((await Lose(p, 4)).Success);

        var byLot = await _docs.LotsAsync(p.Id, _store.Id);
        Assert.Equal(4, Assert.Single(byLot).QtyOnHand); // L-SOON (3) gone first, then 1 of L-LATE
        Assert.Equal("L-LATE", byLot[0].LotNo);
        Assert.Equal(2, _db.Set<StockMovement>().Count(m => m.Qty < 0)); // one movement per lot
    }

    [Fact]
    public async Task ALotCantGoNegativeAndNeedsANumberToComeIn()
    {
        var p = NewProduct("Iogurte", StockTracking.Lot);
        Assert.Equal("stock.lot_required", (await Receive(p, 5, 20m)).ErrorCode);
        await Receive(p, 5, 20m, "L1", Today.AddDays(9));

        var fromLot = await Lose(p, 6, lot: "L1");

        Assert.Equal("stock.short", fromLot.ErrorCode);
    }

    [Fact]
    public async Task SerialsComeInOneByOneAndLeaveOnlyFromTheirWarehouse()
    {
        var p = NewProduct("Telemóvel", StockTracking.Serial);
        Assert.Equal("stock.serial_count", (await Receive(p, 2, 500m, serials: ["SN1"])).ErrorCode);
        Assert.True((await Receive(p, 2, 500m, serials: ["sn1", "SN2"])).Success);
        Assert.Equal("stock.serial_in_stock", (await Receive(p, 1, 500m, serials: ["SN1"])).ErrorCode);

        Assert.Equal("stock.serial_not_here", (await Lose(p, 1, serials: ["SN9"])).ErrorCode);
        Assert.True((await Lose(p, 1, serials: ["SN2"])).Success);

        Assert.Equal(["SN1"], await _docs.SerialsAsync(p.Id, _store.Id));
        Assert.Equal(SerialStatus.Scrapped, _db.Set<SerialUnit>().Single(s => s.Value == "SN2").Status);
        Assert.Equal(1, OnHand(p));
    }

    [Fact]
    public async Task LossesAreValuedAtTheAverageCost()
    {
        var p = NewProduct("Coca Cola");
        await Receive(p, 10, 30m);
        await Receive(p, 10, 40m);

        await Lose(p, 3);

        var line = _db.Set<StockAdjustmentLine>().Single();
        Assert.Equal(-105m, line.TotalCost); // 3 × 35
        Assert.Equal(MovementType.Loss, _db.Set<StockMovement>().Single(m => m.Qty < 0).MovementType);
    }

    [Fact]
    public async Task CorrectionsCanAddOrRemove()
    {
        var p = NewProduct("Coca Cola");
        await Receive(p, 10, 30m);

        await _docs.CreateAdjustmentAsync(new CreateAdjustmentRequest(_store.Id, Today, 2, "Contagem", null,
            [new StockDocLine(p.Id, 2, _un.Id, null, null, null, null)]), null);
        await _docs.CreateAdjustmentAsync(new CreateAdjustmentRequest(_store.Id, Today, 2, "Contagem", null,
            [new StockDocLine(p.Id, -5, _un.Id, null, null, null, null)]), null);

        Assert.Equal(7, OnHand(p));
        Assert.Contains(_db.Set<StockMovement>(), m => m.MovementType == MovementType.AdjustmentIn && m.Qty == 2);
        Assert.Contains(_db.Set<StockMovement>(), m => m.MovementType == MovementType.AdjustmentOut && m.Qty == -5);
    }

    [Fact]
    public async Task VoidingAReceiptReversesItExactly()
    {
        var p = NewProduct("Iogurte", StockTracking.Lot);
        var receipt = (await Receive(p, 5, 20m, "L1", Today.AddDays(9))).Id!.Value;

        Assert.True((await _docs.VoidAsync(StockDocumentService.ReceiptSource, receipt)).Success);

        Assert.Equal(0, OnHand(p));
        Assert.Equal(0, _db.Set<StockMovement>().Sum(m => m.Qty));
        Assert.Single(_db.Set<StockMovement>(), m => m.ReversalOfId != null);
        Assert.Equal("document.not_found", (await _docs.VoidAsync(StockDocumentService.ReceiptSource, receipt)).ErrorCode); // only once
    }

    [Fact]
    public async Task AReceiptCantBeVoidedOnceItsStockIsUsed()
    {
        var p = NewProduct("Coca Cola");
        var receipt = (await Receive(p, 5, 30m)).Id!.Value;
        await Lose(p, 4);

        var result = await _docs.VoidAsync(StockDocumentService.ReceiptSource, receipt);

        Assert.Equal("stock.already_used", result.ErrorCode);
        Assert.Equal(1, OnHand(p));
    }

    [Fact]
    public async Task VoidingALossPutsTheSameSerialsBack()
    {
        var p = NewProduct("Telemóvel", StockTracking.Serial);
        await Receive(p, 1, 500m, serials: ["SN1"]);
        var loss = (await Lose(p, 1, serials: ["SN1"])).Id!.Value;

        await _docs.VoidAsync(StockDocumentService.AdjustmentSource, loss);

        Assert.Equal(["SN1"], await _docs.SerialsAsync(p.Id, _store.Id));
        Assert.Empty(await _stock.FindDifferencesAsync());
    }

    [Fact]
    public async Task OtherUnitsAreConvertedToTheStockUnit()
    {
        var p = NewProduct("Água 1.5L");

        await Receive(p, 2, 240m, unit: _box.Id); // 2 boxes at 240 each

        Assert.Equal(24, OnHand(p));
        Assert.Equal(20m, Cost(p).AvgCost); // 240 per box / 12
    }

    [Fact]
    public async Task TheLedgerShowsARunningBalanceNewestFirst()
    {
        var p = NewProduct("Coca Cola");
        await Receive(p, 10, 30m);
        await Lose(p, 3);

        var ledger = await _docs.MovementsAsync(p.Id, [_store.Id], null, null,
            _ => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>()));

        Assert.Equal([7m, 10m], ledger.Select(m => m.Balance));
        Assert.Equal("NO-2", ledger[0].DocumentNumber);
    }

    private sealed class FakeNumbering : IDocumentNumbering
    {
        private int _next;

        public Task<string> NextAsync(string documentType, DateOnly businessDate, Guid? tillId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult($"NO-{++_next}");
    }
}
