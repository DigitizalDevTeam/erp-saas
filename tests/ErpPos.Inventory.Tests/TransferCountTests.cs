using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Tests;

/// <summary>Transfers with in-transit, and stock counts (PRODUCTS-INVENTORY §3.5).</summary>
public sealed class TransferCountTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 11, 27);
    private readonly ErpPosDbContext _db;
    private readonly StockService _stock;
    private readonly StockDocumentService _docs;
    private readonly TransferService _transfers;
    private readonly CountService _counts;
    private readonly Warehouse _store;
    private readonly Warehouse _kitchen;
    private readonly Warehouse _transit;
    private readonly Unit _un;

    public TransferCountTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new InventoryModel()]);
        _un = new Unit("Unit", "un", UnitKind.Count, 0);
        _store = new Warehouse("B01-A", "Store", Guid.NewGuid(), WarehouseKind.Store);
        _kitchen = new Warehouse("B01-K", "Kitchen", _store.BranchId, WarehouseKind.Kitchen);
        _transit = new Warehouse("TRANSIT", "In transit", null, WarehouseKind.Transit);
        _db.AddRange(_un, _store, _kitchen, _transit);
        _db.SaveChanges();
        var numbering = new FakeNumbering();
        _stock = new StockService(_db, new SystemClock(), new SystemActor());
        _docs = new StockDocumentService(_db, _stock, new UnitConverter(_db), numbering, new SystemActor());
        _transfers = new TransferService(_db, _stock, new UnitConverter(_db), numbering, new SystemActor(), new SystemClock());
        _counts = new CountService(_db, _stock, numbering, new SystemActor(), new SystemClock());
    }

    public void Dispose() => _db.Dispose();

    private Product NewProduct(string name, StockTracking tracking = StockTracking.None)
    {
        var p = new Product(ProductKind.StockItem, name.ToUpperInvariant().Replace(' ', '-'), name, _un.Id) { Tracking = tracking, CostPrice = 10 };
        _db.Add(p);
        _db.SaveChanges();
        return p;
    }

    private Task<InventoryResult> Receive(Product p, decimal qty, decimal cost, string? lot = null, DateOnly? expiry = null, IReadOnlyList<string>? serials = null) =>
        _docs.CreateReceiptAsync(new CreateReceiptRequest(_store.Id, Today, 1, null, [new StockDocLine(p.Id, qty, _un.Id, cost, lot, expiry, serials)]));

    private decimal OnHand(Product p, Warehouse w) =>
        _db.Set<StockBalance>().AsNoTracking().Where(b => b.ProductId == p.Id && b.WarehouseId == w.Id).Sum(b => b.QtyOnHand);

    private async Task<Guid> Transfer(Product p, decimal qty, bool send = true, bool receive = false, IReadOnlyList<string>? serials = null)
    {
        var result = await _transfers.CreateAsync(new CreateTransferRequest(_store.Id, _kitchen.Id, Today, null,
            [new StockDocLine(p.Id, qty, _un.Id, null, null, null, serials)], send, receive));
        Assert.True(result.Success, result.ErrorMessage);
        return result.Id!.Value;
    }

    [Fact]
    public async Task SendingPutsGoodsInTransitAndReceivingDeliversThemAtTheirCost()
    {
        var p = NewProduct("Óleo");
        await Receive(p, 10, 120m);
        var id = await Transfer(p, 4);

        Assert.Equal(6, OnHand(p, _store));
        Assert.Equal(4, OnHand(p, _transit));
        Assert.Equal(0, OnHand(p, _kitchen));

        Assert.True((await _transfers.ReceiveAsync(id, new ReceiveTransferRequest([]))).Success);

        Assert.Equal(0, OnHand(p, _transit));
        Assert.Equal(4, OnHand(p, _kitchen));
        Assert.Equal(120m, _db.Set<StockCost>().AsNoTracking().Single(c => c.ProductId == p.Id && c.WarehouseId == _kitchen.Id).AvgCost);
        Assert.Empty(await _stock.FindDifferencesAsync());
    }

    [Fact]
    public async Task WhatDoesNotArriveIsATransitLoss()
    {
        var p = NewProduct("Óleo");
        await Receive(p, 10, 120m);
        var id = await Transfer(p, 4);
        var line = _db.Set<StockTransferLine>().AsNoTracking().Single();

        await _transfers.ReceiveAsync(id, new ReceiveTransferRequest([new ReceiveLine(line.Id, 3, null)]));

        Assert.Equal(3, OnHand(p, _kitchen));
        Assert.Equal(0, OnHand(p, _transit));
        Assert.Contains(_db.Set<StockMovement>(), m => m.MovementType == MovementType.Loss && m.Qty == -1 && m.WarehouseId == _transit.Id);
        Assert.Equal(3, _db.Set<StockTransferLine>().AsNoTracking().Single().ReceivedQty);
    }

    [Fact]
    public async Task LotsTravelWithTheGoods()
    {
        var p = NewProduct("Iogurte", StockTracking.Lot);
        await Receive(p, 5, 20m, "L-SOON", Today.AddDays(3));
        await Receive(p, 5, 20m, "L-LATE", Today.AddDays(30));

        await Transfer(p, 6, receive: true);

        var kitchenLots = await _docs.LotsAsync(p.Id, _kitchen.Id);
        Assert.Equal(["L-SOON", "L-LATE"], kitchenLots.Select(l => l.LotNo));
        Assert.Equal([5m, 1m], kitchenLots.Select(l => l.QtyOnHand));
        Assert.Empty(await _stock.FindDifferencesAsync());
    }

    [Fact]
    public async Task SerialsTravelAndMissingOnesAreScrapped()
    {
        var p = NewProduct("Telemóvel", StockTracking.Serial);
        await Receive(p, 2, 500m, serials: ["SN1", "SN2"]);
        var id = await Transfer(p, 2, serials: ["SN1", "SN2"]);
        var line = _db.Set<StockTransferLine>().AsNoTracking().Single();

        await _transfers.ReceiveAsync(id, new ReceiveTransferRequest([new ReceiveLine(line.Id, 1, ["SN2"])]));

        Assert.Equal(["SN1"], await _docs.SerialsAsync(p.Id, _kitchen.Id));
        Assert.Equal(SerialStatus.Scrapped, _db.Set<SerialUnit>().Single(s => s.Value == "SN2").Status);
    }

    [Fact]
    public async Task CancellingASentTransferReturnsTheGoods()
    {
        var p = NewProduct("Óleo");
        await Receive(p, 10, 120m);
        var id = await Transfer(p, 4);

        Assert.True((await _transfers.CancelAsync(id)).Success);

        Assert.Equal(10, OnHand(p, _store));
        Assert.Equal(0, OnHand(p, _transit));
        Assert.Equal("transfer.status", (await _transfers.ReceiveAsync(id, new ReceiveTransferRequest([]))).ErrorCode);
    }

    [Fact]
    public async Task ADraftMovesNothingAndCantBeReceived()
    {
        var p = NewProduct("Óleo");
        await Receive(p, 10, 120m);
        var id = await Transfer(p, 4, send: false);

        Assert.Equal(10, OnHand(p, _store));
        Assert.Equal("transfer.status", (await _transfers.ReceiveAsync(id, new ReceiveTransferRequest([]))).ErrorCode);
        Assert.True((await _transfers.SendAsync(id)).Success);
        Assert.Equal("transfer.status", (await _transfers.SendAsync(id)).ErrorCode);
    }

    [Fact]
    public async Task SendingMoreThanThereIsIsRefused()
    {
        var p = NewProduct("Óleo");
        await Receive(p, 2, 120m);

        var result = await _transfers.CreateAsync(new CreateTransferRequest(_store.Id, _kitchen.Id, Today, null,
            [new StockDocLine(p.Id, 5, _un.Id, null, null, null, null)], true, false));

        Assert.Equal("stock.short", result.ErrorCode);
        Assert.Empty(_db.Set<StockTransfer>());
    }

    [Fact]
    public async Task ACountPostsOnlyTheCountedDifferences()
    {
        var oil = NewProduct("Óleo");
        var rice = NewProduct("Arroz");
        var salt = NewProduct("Sal");
        await Receive(oil, 10, 120m);
        await Receive(rice, 5, 50m);
        await Receive(salt, 3, 10m);

        var id = (await _counts.StartAsync(new StartCountRequest(_store.Id, Today, null, null))).Id!.Value;
        Assert.Equal("count.open", (await _counts.StartAsync(new StartCountRequest(_store.Id, Today, null, null))).ErrorCode);
        var lines = (await _counts.GetAsync(id))!.Lines;
        await _counts.SaveAsync(id, new SaveCountRequest(
        [
            new CountedQty(lines.Single(l => l.Product == "Óleo").Id, 8),  // 2 missing
            new CountedQty(lines.Single(l => l.Product == "Arroz").Id, 6), // 1 extra
        ]));

        Assert.Equal(2, (await _counts.GetAsync(id))!.Summary.Differences);
        Assert.True((await _counts.PostAsync(id)).Success);

        Assert.Equal(8, OnHand(oil, _store));
        Assert.Equal(6, OnHand(rice, _store));
        Assert.Equal(3, OnHand(salt, _store)); // not counted: unchanged
        Assert.Equal(2, _db.Set<StockMovement>().Count(m => m.MovementType == MovementType.CountAdjustment));
        Assert.Equal("count.status", (await _counts.PostAsync(id)).ErrorCode);
    }

    [Fact]
    public async Task CountedSerialDifferencesMustBeAdjustedWithTheSerials()
    {
        var p = NewProduct("Telemóvel", StockTracking.Serial);
        await Receive(p, 2, 500m, serials: ["SN1", "SN2"]);
        var id = (await _counts.StartAsync(new StartCountRequest(_store.Id, Today, null, null))).Id!.Value;
        var line = (await _counts.GetAsync(id))!.Lines.Single();
        await _counts.SaveAsync(id, new SaveCountRequest([new CountedQty(line.Id, 1)]));

        Assert.Equal("count.serial", (await _counts.PostAsync(id)).ErrorCode);
    }

    private sealed class FakeNumbering : IDocumentNumbering
    {
        private int _next;

        public Task<string> NextAsync(string documentType, DateOnly businessDate, Guid? tillId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult($"NO-{++_next}");
    }
}
