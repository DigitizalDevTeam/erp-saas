using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Domain;
using ErpPos.Sales.Infrastructure;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Contracts;
using ErpPos.Treasury.Domain;
using ErpPos.Treasury.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Tests;

/// <summary>POS documents (PHASE-02 part 1): cash, credit, internal, void, return — erp-saas rules with the plan's fixes.</summary>
public sealed class PosSaleTests : IDisposable
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private readonly ErpPosDbContext _db;
    private readonly PosSaleService _sales;
    private readonly SalesSetupService _setup;
    private readonly CustomerService _customers;
    private readonly StockDocumentService _docs;
    private readonly CashDesk _desk;
    private readonly ShiftService _shifts;
    private readonly RestaurantService _rest;
    private readonly Warehouse _store;
    private readonly Unit _un;
    private readonly Guid _vat = Guid.NewGuid();
    private readonly Guid _branch = Guid.NewGuid();
    private readonly Guid _device = Guid.NewGuid();

    /// <summary>Allowed actions; anything else is "with approval" and needs an approval id.</summary>
    private readonly HashSet<string> _allowed = [];

    public PosSaleTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new ErpPos.Platform.Data.Platform.PlatformModel(), new InventoryModel(), new SalesModel(), new TreasuryModel()]);
        _un = new Unit("Unit", "un", UnitKind.Count, 0);
        _store = new Warehouse("B01-A", "Store", _branch, WarehouseKind.Store);
        _db.AddRange(_un, _store);
        _db.SaveChanges();

        var numbering = new FakeNumbering();
        var actor = new TillActor(_device);
        var stock = new StockService(_db, new SystemClock(), actor);
        _docs = new StockDocumentService(_db, stock, new UnitConverter(_db), numbering, actor);
        var gateway = new StockGateway(_db, stock, new ConsumptionResolver(_db, new UnitConverter(_db)));
        _setup = new SalesSetupService(_db, numbering, new OneBranch(_branch), actor, gateway);
        _customers = new CustomerService(_db, numbering, new SystemClock());
        _desk = new CashDesk(_db, numbering, new SystemClock(), actor);
        _sales = new PosSaleService(_db, gateway, numbering, new Vat16(_vat), _setup, _customers, new SystemClock(), actor, _desk);
        _shifts = new ShiftService(_db, _setup, _desk, new OneBranch(_branch), new SystemClock());
        _rest = new RestaurantService(_db, _setup, _sales, gateway, _desk, new SystemClock(), actor);

        // The till sells from the store.
        var till = _setup.CurrentTillAsync().GetAwaiter().GetResult()!;
        till.WarehouseId = _store.Id;
        _db.SaveChanges();

        // erp-saas: no sale without an open shift.
        Assert.True(_shifts.OpenAsync(new OpenShiftRequest(0)).GetAwaiter().GetResult().Success);
    }

    private static readonly UserNames NoNames = (_, _) => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());

    private async Task<CashSessionDto> Shift() => (await _shifts.StateAsync(NoNames))!.Shift!;

    private decimal Balance(Guid account) => _db.Set<MoneyMovement>().AsNoTracking().Where(m => m.AccountId == account).AsEnumerable().Sum(m => m.SignedAmount);

    public void Dispose() => _db.Dispose();

    private AuthorizeAction Authorize => (action, approval, _) => Task.FromResult(_allowed.Contains(action) || approval is not null);

    private Product NewProduct(string name, decimal price, ProductKind kind = ProductKind.StockItem)
    {
        var p = new Product(kind, name.ToUpperInvariant().Replace(' ', '-'), name, _un.Id) { SalePrice = price, PriceIncludesTax = true, TrackStock = kind is ProductKind.StockItem };
        _db.AddRange(p, new ProductTax(p.Id, _vat));
        _db.SaveChanges();
        return p;
    }

    private async Task Receive(Product p, decimal qty, decimal cost) =>
        Assert.True((await _docs.CreateReceiptAsync(new CreateReceiptRequest(_store.Id, Today, 1, null, [new StockDocLine(p.Id, qty, _un.Id, cost, null, null, null)]))).Success);

    private decimal OnHand(Product p) => _db.Set<StockBalance>().AsNoTracking().Where(b => b.ProductId == p.Id).Sum(b => b.QtyOnHand);

    private async Task<Guid> Method(string code) =>
        (await _setup.PaymentMethodsAsync(false)).Single(m => m.Code == code).Id;

    private Task<PosSaleResult> Sell(PosLineRequest[] lines, PosPaymentRequest[] payments, int type = 0, Guid? customer = null, decimal cartDiscount = 0,
        ApprovalRef[]? approvals = null, Guid? clientId = null) =>
        _sales.CreateAsync(new CreatePosSaleRequest(clientId ?? Guid.NewGuid(), type, customer, null, lines, cartDiscount, 0, payments, null, approvals), Authorize);

    [Fact]
    public void TaxIncludedPricesSplitIntoNetAndVat()
    {
        var rate = new[] { new SaleMath.TaxRate(_vat, "IVA16", 16) };
        var inclusive = SaleMath.Line(2, 116, 0, true, rate);
        Assert.Equal((200m, 32m, 232m), (inclusive.Net, inclusive.Tax, inclusive.Total));

        var exclusive = SaleMath.Line(1, 100, 10, false, rate);
        Assert.Equal((90m, 14.40m, 104.40m), (exclusive.Net, exclusive.Tax, exclusive.Total));

        // 3 × 9.99 incl. 16 %: the total stays what the customer saw.
        Assert.Equal(29.97m, SaleMath.Line(3, 9.99m, 0, true, rate).Total);
        Assert.Equal(10m, SaleMath.Spread(10, [1, 1, 1]).Sum());
    }

    // ---- restaurant --------------------------------------------------------------------------

    private async Task<Guid> Table(string name)
    {
        var areas = await _rest.AreasAsync(_branch);
        var area = areas.Count > 0 ? areas[0].Id : (await _rest.SaveAreaAsync(null, new SaveDiningAreaRequest(_branch, "Sala", 1, true))).Id!.Value;
        return (await _rest.SaveTableAsync(null, new SaveDiningTableRequest(area, name, 4, 1, true))).Id!.Value;
    }

    private Product Dish(string name, decimal price)
    {
        var p = NewProduct(name, price);
        p.ProductionZone = ProductionZone.Kitchen;
        _db.SaveChanges();
        return p;
    }

    private Task<RestaurantResult> Send(Guid table, params (Product P, decimal Qty)[] lines) =>
        _rest.SendAsync(new SendOrderRequest(null, table, 0, 2, null, null, lines.Select(l => new SendLine(l.P.Id, null, l.Qty)).ToList()), Authorize);

    private async Task<FloorTableDto> FloorTable(Guid table) => (await _rest.FloorAsync(null, NoNames))!.Tables.Single(t => t.Id == table);

    [Fact]
    public async Task CloseTableOnlyFreesATableWithNothingToPay()
    {
        var burger = Dish("Hamburguer", 350);
        await Receive(burger, 10, 120);
        var table = await Table("Mesa 9");
        var sent = await Send(table, (burger, 1));
        Assert.True(sent.Success, sent.ErrorMessage);

        // erp-saas: "Pay or cancel the order before closing the table."
        Assert.Equal("rest.table_unpaid", (await _rest.CloseTableAsync(sent.OrderId!.Value)).ErrorCode);

        var line = await _db.Set<TableOrderLine>().AsNoTracking().SingleAsync(l => l.OrderId == sent.OrderId);
        Assert.True((await _rest.VoidLineAsync(line.Id, new VoidLineRequest("Guest left"), null)).Success);
        Assert.True((await _rest.CloseTableAsync(sent.OrderId!.Value)).Success);
        Assert.Empty((await FloorTable(table)).Orders);
    }

    [Fact]
    public async Task AnotherWaitersTableNeedsApprovalAndVoidsPrintATicket()
    {
        var burger = Dish("Hamburguer", 350);
        await Receive(burger, 10, 120);
        var table = await Table("Mesa 7");
        var sent = await Send(table, (burger, 2));
        Assert.True(sent.Success, sent.ErrorMessage);

        // The table now belongs to another waiter.
        var order = await _db.Set<TableOrder>().SingleAsync(o => o.Id == sent.OrderId);
        order.WaiterId = Guid.NewGuid();
        await _db.SaveChangesAsync();
        var refused = await Send(table, (burger, 1));
        Assert.Equal(("approval.required", RestaurantPermissions.TableOthers), (refused.ErrorCode, refused.ApprovalAction));
        _allowed.Add(RestaurantPermissions.TableOthers);
        Assert.True((await Send(table, (burger, 1))).Success);

        // Voiding a sent line prints a void ticket for the kitchen.
        var line = await _db.Set<TableOrderLine>().AsNoTracking().FirstAsync(l => l.OrderId == sent.OrderId);
        Assert.True((await _rest.VoidLineAsync(line.Id, new VoidLineRequest("Cliente desistiu"), Guid.NewGuid())).Success);
        var prints = new RestaurantPrints(_db, new PlainBranding());
        Assert.True((await prints.VoidTicketAsync(line.Id, "Ana"))!.Pdf.Length > 1000);

        // Floor designer: positions saved and returned on the floor.
        Assert.True((await _rest.SaveLayoutAsync(new SaveTableLayoutRequest([new TableLayoutItem(table, 3, 5, 3, 2, 1)]))).Success);
        var t = await FloorTable(table);
        Assert.Equal((3, 5, 3, 2, 1), (t.PosX!.Value, t.PosY!.Value, t.Width, t.Height, t.Shape));
    }

    private sealed class PlainBranding : ErpPos.Platform.Documents.IDocumentBrandingSource
    {
        public Task<ErpPos.Platform.Documents.DocumentBranding> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ErpPos.Platform.Documents.DocumentBranding("Loja", null, null, null, null, null, "#1F6FB2", null, null, "pt", "MZN"));
    }

    [Fact]
    public async Task SendingToTheKitchenTakesStockOnceAndPayingFreesTheTable()
    {
        var burger = Dish("Burger", 250);
        var cola = NewProduct("Cola", 116);
        await Receive(burger, 10, 100);
        await Receive(cola, 10, 50);
        var t1 = await Table("1");

        var sent = await Send(t1, (burger, 2), (cola, 1));
        Assert.True(sent.Success, sent.ErrorMessage);
        Assert.Equal((1, 1), (sent.Round, Assert.Single(sent.Zones!)));
        Assert.Equal((8m, 9m), (OnHand(burger), OnHand(cola)));

        // Only the dish goes to production; the bottled drink is served by the waiter.
        var floor = await FloorTable(t1);
        Assert.Equal((616m, 1), (floor.Orders.Single().Total, floor.Orders.Single().PendingCount));
        var line = (await _rest.ProductionAsync(1, NoNames)).Single();
        Assert.True((await _rest.SetLineStatusAsync(line.LineId, new LineStatusRequest(1))).Success);
        Assert.True((await _rest.SetLineStatusAsync(line.LineId, new LineStatusRequest(2))).Success);
        Assert.Equal(1, (await FloorTable(t1)).Orders.Single().ReadyCount);

        var paid = await _rest.PayAsync(sent.OrderId!.Value, new PayOrderRequest(Guid.NewGuid(), 0, null, 0, 0, [new PosPaymentRequest(await Method("CASH"), 700)]), Authorize);
        Assert.True(paid.Success, paid.ErrorMessage);
        Assert.Equal((616m, 84m), (paid.Total, paid.Change));
        Assert.Equal((8m, 9m), (OnHand(burger), OnHand(cola))); // not taken twice
        Assert.Empty((await FloorTable(t1)).Orders);
        var sale = await _db.Set<PosSaleLine>().AsNoTracking().Where(l => l.SaleId == paid.Id).ToListAsync();
        Assert.Contains(sale, l => l.Id == line.LineId && l.CostAmount == 200);
    }

    [Fact]
    public async Task TheKitchenCanSwapAMissingIngredientAndAVoidStillReturnsTheRightStock()
    {
        var beef = NewProduct("Carne", 0);
        var chicken = NewProduct("Frango", 0);
        await Receive(beef, 10, 100);
        await Receive(chicken, 10, 60);
        var burger = Dish("Burger", 250);
        burger.Kind = ProductKind.Composite;
        burger.TrackStock = false;
        var recipe = new Recipe(burger.Id, Guid.Empty, 1, 1, _un.Id) { Status = RecipeStatus.Approved };
        _db.AddRange(recipe, new RecipeLine(recipe.Id, beef.Id, 1, _un.Id));
        await _db.SaveChangesAsync();
        var t1 = await Table("1");
        var sent = await Send(t1, (burger, 2));
        Assert.True(sent.Success, sent.ErrorMessage);
        var line = (await _rest.OrderAsync(sent.OrderId!.Value, NoNames))!.Lines.Single();
        Assert.Equal(("Carne", 2m), (Assert.Single(await _rest.LineIngredientsAsync(line.Id)).Name, (await _rest.LineIngredientsAsync(line.Id))[0].Qty));

        // No beef left in the kitchen: one burger is made with chicken.
        Assert.True((await _rest.SubstituteAsync(line.Id, new SubstituteRequest(beef.Id, chicken.Id, 1))).Success);
        Assert.Equal((9m, 9m), (OnHand(beef), OnHand(chicken)));
        var after = (await _rest.OrderAsync(sent.OrderId!.Value, NoNames))!.Lines.Single();
        Assert.Contains("Frango", after.Note, StringComparison.Ordinal);
        Assert.Equal(160m, _db.Set<TableOrderLine>().AsNoTracking().Single(l => l.Id == line.Id).CostAmount); // 100 + 60
        Assert.Equal("stock.substitute", (await _rest.SubstituteAsync(line.Id, new SubstituteRequest(beef.Id, chicken.Id, 5))).ErrorCode);

        // Voided before cooking: exactly what was taken comes back (1 beef + 1 chicken).
        Assert.True((await _rest.VoidLineAsync(line.Id, new VoidLineRequest("Guest left"), null)).Success);
        Assert.Equal((10m, 10m), (OnHand(beef), OnHand(chicken)));
    }

    private sealed class NoCategories : IProductDirectory
    {
        public Task<ProductSummary?> FindByBarcodeAsync(string barcode, CancellationToken cancellationToken = default) => Task.FromResult<ProductSummary?>(null);

        public Task<PosCatalogDto> PosCatalogAsync(Guid? warehouseId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, string>> CategoryNamesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }

    [Fact]
    public async Task AVoidBeforePreparationReturnsStockAfterwardsItIsALoss()
    {
        var burger = Dish("Burger", 250);
        await Receive(burger, 10, 100);
        var t1 = await Table("1");
        var first = await Send(t1, (burger, 1));
        var a = (await _rest.OrderAsync(first.OrderId!.Value, NoNames))!.Lines.Single().Id;
        await _rest.SetLineStatusAsync(a, new LineStatusRequest(1));
        await Send(t1, (burger, 1));
        var b = (await _rest.OrderAsync(first.OrderId!.Value, NoNames))!.Lines.Single(l => l.Round == 2).Id;
        Assert.Equal(8, OnHand(burger));

        Assert.True((await _rest.VoidLineAsync(b, new VoidLineRequest("Guest changed mind"), null)).Success);
        Assert.Equal(9, OnHand(burger));
        Assert.True((await _rest.VoidLineAsync(a, new VoidLineRequest("Burnt"), null)).Success);
        Assert.Equal(9, OnHand(burger)); // already being cooked: kitchen loss
        Assert.Equal("rest.empty", (await _rest.PayAsync(first.OrderId!.Value, new PayOrderRequest(Guid.NewGuid(), 0, null, 0, 0, []), Authorize)).ErrorCode);
    }

    [Fact]
    public async Task TablesMoveJoinAndSplitAndASplitLineKeepsItsShareOfStock()
    {
        var burger = Dish("Burger", 250);
        var cola = NewProduct("Cola", 116);
        await Receive(burger, 10, 100);
        await Receive(cola, 10, 50);
        var (t1, t2, t3) = (await Table("1"), await Table("2"), await Table("3"));
        var one = await Send(t1, (burger, 2), (cola, 2));
        var two = await Send(t2, (cola, 1));

        Assert.True((await _rest.MoveAsync(two.OrderId!.Value, new MoveOrderRequest(t3))).Success);
        Assert.Empty((await FloorTable(t2)).Orders);
        Assert.True((await _rest.MergeAsync(one.OrderId!.Value, new MergeOrderRequest(t3, null))).Success);
        Assert.Empty((await FloorTable(t3)).Orders);
        var check = (await _rest.OrderAsync(one.OrderId!.Value, NoNames))!;
        Assert.Equal((3, 4), (check.Lines.Count, check.Summary.Guests));

        // One of the two burgers and the joined cola go to a second check on the same table.
        var burgerLine = check.Lines.Single(l => l.ProductId == burger.Id);
        var colaLine = check.Lines.Single(l => l.ProductId == cola.Id && l.Qty == 1);
        var split = await _rest.SplitAsync(one.OrderId!.Value, new SplitOrderRequest([new SplitLine(burgerLine.Id, 1), new SplitLine(colaLine.Id, 1)], null, null));
        Assert.True(split.Success, split.ErrorMessage);
        Assert.Equal(2, (await FloorTable(t1)).Orders.Count);

        var paid = await _rest.PayAsync(split.OrderId!.Value, new PayOrderRequest(Guid.NewGuid(), 0, null, 0, 0, [new PosPaymentRequest(await Method("CASH"), 366)]), Authorize);
        Assert.True(paid.Success, paid.ErrorMessage);
        Assert.Equal(366, paid.Total);

        // Voiding that sale brings back exactly its part: 1 burger (half of the line that left) and 1 cola.
        Assert.True((await _sales.VoidAsync(paid.Id!.Value, new VoidSaleRequest("Wrong check"), null)).Success);
        Assert.Equal((9m, 8m), (OnHand(burger), OnHand(cola)));
    }

    [Fact]
    public async Task AShiftCountsTheDrawerAndClosesWithOverOrShort()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        Assert.True((await _shifts.CashAsync(new CashMoveRequest(4, 500, null, null, "Change"))).Success);
        Assert.True((await Sell([new PosLineRequest(cola.Id, null, 2)], [new PosPaymentRequest(await Method("CASH"), 300)])).Success);
        Assert.True((await _shifts.CashAsync(new CashMoveRequest(5, 200, null, null, "To the safe"))).Success);
        Assert.Equal("cash.reason", (await _shifts.CashAsync(new CashMoveRequest(6, 50, null, null, null))).ErrorCode);
        Assert.True((await _shifts.CashAsync(new CashMoveRequest(6, 50, null, "Fuel", null))).Success);
        Assert.Equal("cash.not_enough", (await _shifts.CashAsync(new CashMoveRequest(5, 5000, null, null, null))).ErrorCode);

        // X report: 0 float + 500 in + 232 sale (300 given, 68 change) − 200 drop − 50 expense.
        var shift = await Shift();
        var x = (await _shifts.ReportAsync(shift.Id, NoNames))!;
        Assert.Equal((1, 232m, 482m), (x.SalesCount, x.SalesTotal, x.Cash.Expected));
        Assert.Equal(232m, x.ByMethod.Single().Amount);

        // Z: 2.00 short needs a reason; the drawer then holds what was counted.
        Assert.Equal("shift.reason", (await _shifts.CloseAsync(shift.Id, new CloseShiftRequest(480, null))).ErrorCode);
        Assert.True((await _shifts.CloseAsync(shift.Id, new CloseShiftRequest(480, "Coins missing"))).Success);
        var z = (await _shifts.ReportAsync(shift.Id, NoNames))!;
        Assert.Equal((1, 482m, 480m, -2m), (z.Shift.Status, z.Shift.ExpectedCash, z.Shift.CountedCash, z.Shift.Difference));
        Assert.Equal(480, Balance(shift.AccountId));

        // The next shift suggests what the drawer holds; a different float is recorded.
        Assert.Equal(480, (await _shifts.StateAsync(NoNames))!.SuggestedFloat);
        Assert.True((await _shifts.OpenAsync(new OpenShiftRequest(400))).Success);
        Assert.Equal(400, Balance(shift.AccountId));
        Assert.Equal(400, (await _shifts.ReportAsync((await Shift()).Id, NoNames))!.Cash.Expected);
    }

    [Fact]
    public async Task NoSaleWithoutAShiftAndNoneOnAClosedDay()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        var shift = await Shift();
        Assert.Equal("day.open_shifts", (await _shifts.CloseDayAsync(new DayCloseRequest(null, null, null))).ErrorCode);
        Assert.Equal("shift.already_open", (await _shifts.OpenAsync(new OpenShiftRequest(0))).ErrorCode);

        Assert.True((await _shifts.CloseAsync(shift.Id, new CloseShiftRequest(0, null))).Success);
        Assert.Equal("pos.no_shift", (await Sell([new PosLineRequest(cola.Id, null, 1)], [new PosPaymentRequest(await Method("CASH"), 116)])).ErrorCode);

        Assert.True((await _shifts.CloseDayAsync(new DayCloseRequest(null, null, null))).Success);
        Assert.Equal("shift.day_closed", (await _shifts.OpenAsync(new OpenShiftRequest(0))).ErrorCode);
        var day = (await _shifts.DayAsync(null, null, NoNames))!;
        Assert.True(day.Closed);
        Assert.Single(day.Shifts);

        Assert.True((await _shifts.ReopenDayAsync(new DayCloseRequest(null, null, null))).Success);
        Assert.True((await _shifts.OpenAsync(new OpenShiftRequest(0))).Success);
        Assert.True((await Sell([new PosLineRequest(cola.Id, null, 1)], [new PosPaymentRequest(await Method("CASH"), 116)])).Success);
    }

    [Fact]
    public async Task CardMoneyGoesToItsAccountAndVoidsAndRefundsGiveItBack()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        var bank = new MoneyAccount("BCI", "BCI card terminal", MoneyAccountKind.Bank);
        _db.Add(bank);
        await Method("CASH"); // seeds the default methods
        var card = await _db.Set<PaymentMethod>().SingleAsync(m => m.Code == "CARD");
        card.AccountId = bank.Id;
        await _db.SaveChangesAsync();
        var drawer = (await Shift()).AccountId;

        var byCard = await Sell([new PosLineRequest(cola.Id, null, 1)], [new PosPaymentRequest(card.Id, 116, "4411")]);
        var byCash = await Sell([new PosLineRequest(cola.Id, null, 2)], [new PosPaymentRequest(await Method("CASH"), 232)]);
        Assert.Equal((116m, 232m), (Balance(bank.Id), Balance(drawer)));

        Assert.True((await _sales.VoidAsync(byCard.Id!.Value, new VoidSaleRequest("Wrong card"), null)).Success);
        Assert.Equal(0, Balance(bank.Id));

        var line = await _db.Set<PosSaleLine>().AsNoTracking().SingleAsync(l => l.SaleId == byCash.Id);
        Assert.True((await _sales.ReturnAsync(new CreateReturnRequest(Guid.NewGuid(), byCash.Id!.Value, [new ReturnLineRequest(line.Id, 1)], [], "Broken"))).Success);
        Assert.Equal(116, Balance(drawer));
        var x = (await _shifts.ReportAsync((await Shift()).Id, NoNames))!;
        Assert.Equal((1, 116m, 1, 116m), (x.ReturnCount, x.Returns, x.VoidCount, x.VoidTotal));
        Assert.Equal((232m, 116m, 116m), (x.Cash.CashSales, x.Cash.CashRefunds, x.Cash.Expected));
    }

    [Fact]
    public async Task ANewTillSellsFromItsBranchAndOnlyFromItsBranchWarehouses()
    {
        // Registered on first use with the branch's first selling warehouse.
        var till = await _db.Set<Till>().AsNoTracking().SingleAsync();
        Assert.Equal((_branch, (Guid?)_store.Id), (till.BranchId, till.WarehouseId));

        var other = new Warehouse("B02-A", "Other branch", Guid.NewGuid(), WarehouseKind.Store);
        _db.Add(other);
        await _db.SaveChangesAsync();
        var refused = await _setup.SaveTillAsync(till.Id, new SaveTillRequest(_branch, "Caixa 1", other.Id, true));
        Assert.Equal("till.warehouse", refused.ErrorCode);
        Assert.True((await _setup.SaveTillAsync(till.Id, new SaveTillRequest(_branch, "Caixa 1", _store.Id, true))).Success);
    }

    [Fact]
    public async Task ALineCanBeSoldFromAnotherWarehouseOfTheBranch()
    {
        var central = new Warehouse("B01-C", "Central", _branch, WarehouseKind.Store);
        _db.Add(central);
        await _db.SaveChangesAsync();
        var water = NewProduct("Water", 40);
        Assert.True((await _docs.CreateReceiptAsync(new CreateReceiptRequest(central.Id, Today, 1, null, [new StockDocLine(water.Id, 24, _un.Id, 22, null, null, null)]))).Success);

        // The till's store has none; the picker chose the central warehouse for this line.
        var r = await Sell([new PosLineRequest(water.Id, null, 2, WarehouseId: central.Id)], [new PosPaymentRequest(await Method("CASH"), 80)]);

        Assert.True(r.Success, r.ErrorMessage);
        var balances = await _db.Set<StockBalance>().AsNoTracking().Where(b => b.ProductId == water.Id).ToListAsync();
        Assert.Equal(22, balances.Where(b => b.WarehouseId == central.Id).Sum(b => b.QtyOnHand));
        Assert.Equal(0, balances.Where(b => b.WarehouseId == _store.Id).Sum(b => b.QtyOnHand));
        Assert.Equal(central.Id, (await _db.Set<PosSaleLine>().AsNoTracking().SingleAsync()).WarehouseId);
    }

    [Fact]
    public async Task ACashSaleTakesStockGivesChangeAndIsNumberedPerTill()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);

        var r = await Sell([new PosLineRequest(cola.Id, null, 2)], [new PosPaymentRequest(await Method("CASH"), 300)]);

        Assert.True(r.Success, r.ErrorMessage);
        Assert.Equal("#PDV1-00001", r.Number);
        Assert.Equal((232m, 68m), (r.Total, r.Change));
        Assert.Equal(8, OnHand(cola));
        var sale = await _db.Set<PosSale>().AsNoTracking().SingleAsync();
        Assert.Equal((200m, 32m, 100m), (sale.NetTotal, sale.TaxTotal, sale.CostTotal));
        Assert.Equal(232m, (await _db.Set<PosPayment>().AsNoTracking().SingleAsync()).Amount); // cash kept = handed − change
    }

    [Fact]
    public async Task TheSameSaleSentTwiceIsSavedOnce()
    {
        var cola = NewProduct("Coca Cola", 50);
        await Receive(cola, 10, 20);
        var id = Guid.NewGuid();
        var cash = await Method("CASH");

        var first = await Sell([new PosLineRequest(cola.Id, null, 1)], [new PosPaymentRequest(cash, 50)], clientId: id);
        var again = await Sell([new PosLineRequest(cola.Id, null, 1)], [new PosPaymentRequest(cash, 50)], clientId: id);

        Assert.Equal(first.Id, again.Id);
        Assert.Equal(9, OnHand(cola));
    }

    [Fact]
    public async Task PaymentsAreChecked()
    {
        var cola = NewProduct("Coca Cola", 100);
        await Receive(cola, 10, 20);
        var line = new[] { new PosLineRequest(cola.Id, null, 1) };

        Assert.Equal("pos.payment_short", (await Sell(line, [new PosPaymentRequest(await Method("CASH"), 50)])).ErrorCode);
        Assert.Equal("pos.payment_over", (await Sell(line, [new PosPaymentRequest(await Method("CARD"), 150, "1234")])).ErrorCode);
        Assert.Equal("pos.payment_reference", (await Sell(line, [new PosPaymentRequest(await Method("MPESA"), 100)])).ErrorCode);
        Assert.Equal("pos.payment_credit", (await Sell(line, [new PosPaymentRequest(await Method("CREDIT"), 100)])).ErrorCode);

        var mixed = await Sell(line, [new PosPaymentRequest(await Method("CARD"), 60, "5678"), new PosPaymentRequest(await Method("CASH"), 50)]);
        Assert.True(mixed.Success, mixed.ErrorMessage);
        Assert.Equal(10m, mixed.Change);
        Assert.Equal(9, OnHand(cola)); // refused sales took nothing
    }

    [Fact]
    public async Task ADiscountAboveTheLimitNeedsAManager()
    {
        var cola = NewProduct("Coca Cola", 100);
        await Receive(cola, 10, 20);
        var cash = await Method("CASH");

        var asked = await Sell([new PosLineRequest(cola.Id, null, 1)], [new PosPaymentRequest(cash, 100)], cartDiscount: 20);
        Assert.Equal(("approval.required", SalesPermissions.DiscountOverLimit), (asked.ErrorCode, asked.ApprovalAction));

        var approved = await Sell([new PosLineRequest(cola.Id, null, 1)], [new PosPaymentRequest(cash, 80)], cartDiscount: 20,
            approvals: [new ApprovalRef(SalesPermissions.DiscountOverLimit, Guid.NewGuid())]);
        Assert.True(approved.Success, approved.ErrorMessage);
        Assert.Equal(80m, approved.Total);
    }

    [Fact]
    public async Task CreditSalesNeedACustomerAndRespectTheLimit()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        var save = await _customers.SaveAsync(null, new SaveCustomerRequest(null, "Restaurante Sol", "400111222", null, null, null, 300, 30, null, true, null));
        var customer = save.Id!.Value;
        await _setup.EnsureDefaultsAsync();
        var walkIn = (await _setup.SettingsAsync()).WalkInCustomerId;

        Assert.Equal("pos.credit_customer", (await Sell([new PosLineRequest(cola.Id, null, 1)], [], type: 1, customer: walkIn)).ErrorCode);

        // erp-saas "give pos credit": without it, a credit sale asks for a manager.
        var noRight = await Sell([new PosLineRequest(cola.Id, null, 1)], [], type: 1, customer: customer);
        Assert.Equal(("approval.required", SalesPermissions.CreditPayment), (noRight.ErrorCode, noRight.ApprovalAction));
        _allowed.Add(SalesPermissions.CreditPayment);

        var first = await Sell([new PosLineRequest(cola.Id, null, 2)], [], type: 1, customer: customer);
        Assert.True(first.Success, first.ErrorMessage);
        Assert.StartsWith("#CRD1-", first.Number, StringComparison.Ordinal);
        Assert.Equal(232m, (await _customers.BalanceAsync(customer))!.Outstanding);

        var over = await Sell([new PosLineRequest(cola.Id, null, 1)], [], type: 1, customer: customer);
        Assert.Equal(SalesPermissions.CreditOverLimit, over.ApprovalAction);
    }

    [Fact]
    public async Task InternalConsumptionIsValuedAtCostWithoutTaxOrPayment()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 40);

        var r = await Sell([new PosLineRequest(cola.Id, null, 3)], [], type: 2);

        Assert.True(r.Success, r.ErrorMessage);
        Assert.StartsWith("#INT1-", r.Number, StringComparison.Ordinal);
        Assert.Equal(120m, r.Total);
        var sale = await _db.Set<PosSale>().AsNoTracking().SingleAsync();
        Assert.Equal(0m, sale.TaxTotal);
        Assert.Equal(MovementType.InternalConsumption, (await _db.Set<StockMovement>().AsNoTracking().SingleAsync(m => m.SourceId == sale.Id)).MovementType);
        Assert.Equal("pos.internal", (await Sell([new PosLineRequest(cola.Id, null, 1)], [new PosPaymentRequest(await Method("CASH"), 1)], type: 2)).ErrorCode);
    }

    [Fact]
    public async Task AKitSellsItsComponents()
    {
        var burger = NewProduct("Burger", 200);
        var cola = NewProduct("Coca Cola", 50);
        var menu = NewProduct("Menu", 220, ProductKind.Kit);
        _db.AddRange(new KitComponent(menu.Id, burger.Id, 1, _un.Id), new KitComponent(menu.Id, cola.Id, 1, _un.Id));
        await _db.SaveChangesAsync();
        await Receive(burger, 5, 80);
        await Receive(cola, 5, 20);

        var r = await Sell([new PosLineRequest(menu.Id, null, 2)], [new PosPaymentRequest(await Method("CASH"), 440)]);

        Assert.True(r.Success, r.ErrorMessage);
        Assert.Equal((3m, 3m), (OnHand(burger), OnHand(cola)));
        Assert.Equal(200m, (await _db.Set<PosSale>().AsNoTracking().SingleAsync()).CostTotal); // 2 × (80 + 20)
    }

    [Fact]
    public async Task ShortStockNeedsAManagerAndIsThenAllowed()
    {
        var cola = NewProduct("Coca Cola", 50);
        await Receive(cola, 1, 20);
        var cash = await Method("CASH");

        var asked = await Sell([new PosLineRequest(cola.Id, null, 3)], [new PosPaymentRequest(cash, 150)]);
        Assert.Equal(SalesPermissions.NegativeStock, asked.ApprovalAction);
        Assert.Equal(1, OnHand(cola));

        var approved = await Sell([new PosLineRequest(cola.Id, null, 3)], [new PosPaymentRequest(cash, 150)],
            approvals: [new ApprovalRef(SalesPermissions.NegativeStock, Guid.NewGuid())]);
        Assert.True(approved.Success, approved.ErrorMessage);
        Assert.Equal(-2, OnHand(cola));
    }

    [Fact]
    public async Task AVoidPutsTheStockBackOnce()
    {
        var cola = NewProduct("Coca Cola", 50);
        await Receive(cola, 10, 20);
        var r = await Sell([new PosLineRequest(cola.Id, null, 4)], [new PosPaymentRequest(await Method("CASH"), 200)]);

        Assert.True((await _sales.VoidAsync(r.Id!.Value, new VoidSaleRequest("Cliente desistiu"), null)).Success);
        Assert.Equal(10, OnHand(cola));
        Assert.Equal(PosSaleStatus.Voided, (await _db.Set<PosSale>().AsNoTracking().SingleAsync()).Status);
        Assert.Equal("pos.already_voided", (await _sales.VoidAsync(r.Id.Value, new VoidSaleRequest("again"), null)).ErrorCode);
    }

    [Fact]
    public async Task APartialReturnRefundsItsShareAndBlocksTheVoid()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        var sale = await Sell([new PosLineRequest(cola.Id, null, 2)], [new PosPaymentRequest(await Method("CASH"), 232)]);
        var line = await _db.Set<PosSaleLine>().AsNoTracking().SingleAsync(l => l.SaleId == sale.Id);

        var ret = await _sales.ReturnAsync(new CreateReturnRequest(Guid.NewGuid(), sale.Id!.Value, [new ReturnLineRequest(line.Id, 1)], [], "Garrafa partida"));

        Assert.True(ret.Success, ret.ErrorMessage);
        Assert.StartsWith("#DEV1-", ret.Number, StringComparison.Ordinal);
        Assert.Equal(116m, ret.Total);
        Assert.Equal(9, OnHand(cola));
        Assert.Equal("pos.return_qty", (await _sales.ReturnAsync(new CreateReturnRequest(Guid.NewGuid(), sale.Id.Value, [new ReturnLineRequest(line.Id, 2)], [], "x"))).ErrorCode);
        Assert.Equal("pos.void_returned", (await _sales.VoidAsync(sale.Id.Value, new VoidSaleRequest("x"), null)).ErrorCode);
    }

    [Fact]
    public async Task HalfALineReturnsExactlyHalfItsTotal()
    {
        var cola = NewProduct("Coca Cola", 50); // 50 incl. 16 %: net 43.10, tax 6.90 per unit
        await Receive(cola, 10, 20);
        var sale = await Sell([new PosLineRequest(cola.Id, null, 2)], [new PosPaymentRequest(await Method("CASH"), 100)]);
        var line = await _db.Set<PosSaleLine>().AsNoTracking().SingleAsync(l => l.SaleId == sale.Id);

        var ret = await _sales.ReturnAsync(new CreateReturnRequest(Guid.NewGuid(), sale.Id!.Value, [new ReturnLineRequest(line.Id, 1)], [], "x"));

        Assert.Equal(50.00m, ret.Total);
        var r = await _db.Set<PosSale>().AsNoTracking().SingleAsync(s => s.Id == ret.Id);
        Assert.Equal(r.Total, r.NetTotal + r.TaxTotal);
        Assert.Equal(r.TaxTotal, await _db.Set<PosSaleTax>().AsNoTracking().Where(t => t.SaleId == ret.Id).SumAsync(t => t.TaxAmount));
    }

    [Fact]
    public async Task BranchPricesAndPriceLevelsChangeTheCharge()
    {
        var cola = NewProduct("Coca Cola", 50);
        await Receive(cola, 10, 20);
        await _setup.SaveBranchPricesAsync(cola.Id, new SaveBranchPricesRequest([new BranchPriceDto(_branch, null, 60)]));
        var level = await _setup.SavePriceLevelAsync(null, new SavePriceLevelRequest("Revenda 10%", 0, 10, true));
        var customer = (await _customers.SaveAsync(null, new SaveCustomerRequest(null, "Loja Revenda", null, null, null, null, 0, 0, level.Id, true, null))).Id;

        var walkIn = await _sales.QuoteAsync(new QuoteRequest(null, null, [new PosLineRequest(cola.Id, null, 1)]));
        var reseller = await _sales.QuoteAsync(new QuoteRequest(customer, null, [new PosLineRequest(cola.Id, null, 1)]));

        Assert.Equal(60m, walkIn[0].UnitPrice);
        Assert.Equal(54m, reseller[0].UnitPrice);
    }

    // ---- ERP SaaS sync (P4) --------------------------------------------------------------------

    [Fact]
    public async Task ASaleGoesToTheOutboxWithItAndIsSentAsTheCustomerPaid()
    {
        var cola = NewProduct("Cola", 116); // 116 incl. 16 % VAT
        await Receive(cola, 10, 50);
        var r = await _sales.CreateAsync(new CreatePosSaleRequest(Guid.NewGuid(), 0, null, null, [new PosLineRequest(cola.Id, null, 2)], 10, 20,
            [new PosPaymentRequest(await Method("CASH"), 300)], null, null), Authorize);
        Assert.True(r.Success, r.ErrorMessage);

        // Written with the sale, in the same save.
        var entry = Assert.Single(_db.Set<ErpPos.Platform.Data.Platform.SyncOutboxEntry>().AsNoTracking());
        Assert.Equal(("sale.completed", r.Id!.Value, ErpPos.Platform.Data.Platform.SyncOutboxStatus.Pending), (entry.Type, entry.AggregateId, entry.Status));

        // ERP SaaS ids of what the sale refers to.
        var till = (await _setup.CurrentTillAsync())!;
        _db.AddRange(new ErpPos.Platform.Data.Platform.CloudMapEntry("branches", 41, till.BranchId),
            new ErpPos.Platform.Data.Platform.CloudMapEntry("warehouses", 51, _store.Id),
            new ErpPos.Platform.Data.Platform.CloudMapEntry("products", 33, cola.Id));
        await _db.SaveChangesAsync();

        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddSalesModule();
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var source = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetServices<ErpPos.Platform.Data.Platform.ICloudEventSource>(provider).Single(s => s.Types.Contains("sale.completed"));
        var payload = System.Text.Json.JsonSerializer.SerializeToElement(
            await source.BuildAsync(entry, new ErpPos.Platform.Data.Platform.CloudImportContext(_db, Guid.Empty), default));

        Assert.Equal((41, 51, "cash_sale"), (payload.GetProperty("branch_id").GetInt64(), payload.GetProperty("warehouse_id").GetInt64(), payload.GetProperty("document_type").GetString()));
        var line = payload.GetProperty("lines")[0];
        Assert.Equal((33L, 2m, 16m), (line.GetProperty("product_id").GetInt64(), line.GetProperty("qty").GetDecimal(), line.GetProperty("tax_rate").GetDecimal()));
        Assert.Equal(222m, line.GetProperty("total").GetDecimal()); // 232 − 10 cart discount: already inside the line
        Assert.Equal(111m, line.GetProperty("unit_price").GetDecimal()); // effective price, tax included
        Assert.Equal(0m, payload.GetProperty("discount").GetDecimal());
        Assert.Equal(20m, payload.GetProperty("tip").GetDecimal());
        var pay = Assert.Single(payload.GetProperty("payments").EnumerateArray());
        Assert.Equal(("cash", 222m), (pay.GetProperty("method").GetString(), pay.GetProperty("amount").GetDecimal())); // 300 − 58 change − 20 tip
        Assert.Equal(Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), payload.GetProperty("business_date").GetString());

        // A void is an event of its own.
        Assert.True((await _sales.VoidAsync(r.Id.Value, new VoidSaleRequest("Wrong"), null)).Success);
        Assert.Contains(_db.Set<ErpPos.Platform.Data.Platform.SyncOutboxEntry>().AsNoTracking(), e => e.Type == "sale.voided" && e.AggregateId == r.Id.Value);
    }
}
