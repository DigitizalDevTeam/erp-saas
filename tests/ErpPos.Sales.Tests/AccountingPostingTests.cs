using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Domain;
using ErpPos.Accounting.Infrastructure;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Domain;
using ErpPos.Sales.Infrastructure;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Contracts;
using ErpPos.Treasury.Domain;
using ErpPos.Treasury.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Tests;

/// <summary>Posting engine (PHASE-02 part 4): POS, stock and money post balanced journals through the account mapping.</summary>
public sealed class AccountingPostingTests : IDisposable
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private readonly ErpPosDbContext _db;
    private readonly PosSaleService _sales;
    private readonly SalesSetupService _setup;
    private readonly CustomerService _customers;
    private readonly StockDocumentService _docs;
    private readonly ShiftService _shifts;
    private readonly AccountingService _acc;
    private readonly Warehouse _store;
    private readonly Unit _un;
    private readonly Guid _vat = Guid.NewGuid();
    private readonly Guid _branch = Guid.NewGuid();

    public AccountingPostingTests()
    {
        var clock = new SystemClock();
        var actor = new TillActor(Guid.NewGuid());
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new SaveHookInterceptor([new PostingHook(clock, actor)]), new AuditInterceptor(clock, actor))
            .Options;
        _db = new ErpPosDbContext(options, [new InventoryModel(), new SalesModel(), new TreasuryModel(), new AccountingModel()]);
        _acc = new AccountingService(_db, clock, actor);
        _acc.EnsureDefaultsAsync().GetAwaiter().GetResult();

        _un = new Unit("Unit", "un", UnitKind.Count, 0);
        _store = new Warehouse("B01-A", "Store", _branch, WarehouseKind.Store);
        _db.AddRange(_un, _store);
        _db.SaveChanges();

        var numbering = new FakeNumbering();
        var stock = new StockService(_db, clock, actor);
        _docs = new StockDocumentService(_db, stock, new UnitConverter(_db), numbering, actor);
        var gateway = new StockGateway(_db, stock, new ConsumptionResolver(_db, new UnitConverter(_db)));
        _setup = new SalesSetupService(_db, numbering, new OneBranch(_branch), actor, gateway);
        _customers = new CustomerService(_db, numbering, clock);
        var desk = new CashDesk(_db, numbering, clock, actor);
        _sales = new PosSaleService(_db, gateway, numbering, new Vat16(_vat), _setup, _customers, clock, actor, desk);
        _shifts = new ShiftService(_db, _setup, desk, new OneBranch(_branch), clock);

        var till = _setup.CurrentTillAsync().GetAwaiter().GetResult()!;
        till.WarehouseId = _store.Id;
        _db.SaveChanges();
        Assert.True(_shifts.OpenAsync(new OpenShiftRequest(0)).GetAwaiter().GetResult().Success);
    }

    public void Dispose() => _db.Dispose();

    private static AuthorizeAction Authorize => (_, _, _) => Task.FromResult(true);

    private Product NewProduct(string name, decimal price)
    {
        var p = new Product(ProductKind.StockItem, name.ToUpperInvariant().Replace(' ', '-'), name, _un.Id) { SalePrice = price, PriceIncludesTax = true, TrackStock = true };
        _db.AddRange(p, new ProductTax(p.Id, _vat));
        _db.SaveChanges();
        return p;
    }

    private async Task Receive(Product p, decimal qty, decimal cost) =>
        Assert.True((await _docs.CreateReceiptAsync(new CreateReceiptRequest(_store.Id, Today, 1, null, [new StockDocLine(p.Id, qty, _un.Id, cost, null, null, null)]))).Success);

    private async Task<Guid> Method(string code) => (await _setup.PaymentMethodsAsync(false)).Single(m => m.Code == code).Id;

    private Task<PosSaleResult> Sell(Product p, decimal qty, PosPaymentRequest[] payments, int type = 0, Guid? customer = null) =>
        _sales.CreateAsync(new CreatePosSaleRequest(Guid.NewGuid(), type, customer, null, [new PosLineRequest(p.Id, null, qty)], 0, 0, payments, null, null), Authorize);

    /// <summary>Balance (debit − credit) of the account with this code, over all journals.</summary>
    private decimal Bal(string code)
    {
        var id = _db.Set<LedgerAccount>().AsNoTracking().Single(a => a.Code == code).Id;
        return _db.Set<JournalLine>().AsNoTracking().Where(l => l.AccountId == id).AsEnumerable().Sum(l => l.Debit - l.Credit);
    }

    private decimal OnHand(Product p) =>
        _db.Set<StockBalance>().AsNoTracking().Where(b => b.ProductId == p.Id).AsEnumerable().Sum(b => b.QtyOnHand);

    private async Task AssertBooksBalance()
    {
        var tb = await _acc.TrialBalanceAsync(Today.AddYears(-1), Today.AddDays(1), null, "en");
        Assert.True(tb.Balanced);
        Assert.Equal(0, Bal("459")); // POS clearing comes back to zero
        foreach (var j in _db.Set<Journal>().AsNoTracking().ToList())
        {
            var lines = _db.Set<JournalLine>().AsNoTracking().Where(l => l.JournalId == j.Id).ToList();
            Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
            Assert.All(lines, l => Assert.True(l.Debit == 0 || l.Credit == 0));
        }
    }

    [Fact]
    public async Task TheSeededChartAndMappingAreComplete()
    {
        var check = await _acc.CheckAsync("en");
        Assert.Empty(check.MissingKeys);
        var accounts = await _acc.AccountsAsync("en");
        Assert.Contains(accounts, a => a.Code == "711" && a.Name == "Sales of goods" && a.IsPostable);
        Assert.False(accounts.Single(a => a.Code == "71").IsPostable);
        Assert.True(accounts.Single(a => a.Code == "411").IsControl);

        // Running the seed again adds nothing.
        var count = accounts.Count;
        await _acc.EnsureDefaultsAsync();
        Assert.Equal(count, (await _acc.AccountsAsync("en")).Count);
    }

    [Fact]
    public async Task ACashSalePostsCashRevenueVatAndCostOfGoods()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        Assert.Equal((500m, -500m), (Bal("261"), Bal("428")));

        var sale = await Sell(cola, 2, [new PosPaymentRequest(await Method("CASH"), 232)]);
        Assert.True(sale.Success);

        Assert.Equal(232m, Bal("112"));
        Assert.Equal(-200m, Bal("711"));
        Assert.Equal(-32m, Bal("4433"));
        Assert.Equal(100m, Bal("611"));
        Assert.Equal(400m, Bal("261"));

        // One journal for the sale (money, revenue, VAT and cost together), numbered POS…
        var journal = await _db.Set<Journal>().AsNoTracking().SingleAsync(j => j.SourceType == "pos_sale");
        Assert.StartsWith("POS", journal.Number);
        Assert.Equal(sale.Number, journal.Reference);
        var vat = await _db.Set<JournalLine>().AsNoTracking().SingleAsync(l => l.JournalId == journal.Id && l.TaxCodeId == _vat);
        Assert.Equal((32m, -200m), (vat.Credit, vat.TaxBase!.Value));
        await AssertBooksBalance();
    }

    [Fact]
    public async Task ACreditSaleGoesToTheCustomersReceivable()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        var customer = (await _customers.SaveAsync(null, new SaveCustomerRequest(null, "Restaurante Sol", "400111222", null, null, null, 0, 30, null, true, null))).Id!.Value;

        Assert.True((await Sell(cola, 1, [], type: 1, customer: customer)).Success);
        var receivable = await _db.Set<JournalLine>().AsNoTracking().SingleAsync(l => l.PartyType == PartyType.Customer);
        Assert.Equal((116m, customer), (receivable.Debit, receivable.PartyId!.Value));
        Assert.Equal(116m, Bal("411"));
        await AssertBooksBalance();
    }

    [Fact]
    public async Task AVoidAndAReturnTakeTheirShareBackOut()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        var cash = await Method("CASH");
        var voided = await Sell(cola, 1, [new PosPaymentRequest(cash, 116)]);
        var kept = await Sell(cola, 2, [new PosPaymentRequest(cash, 232)]);

        Assert.True((await _sales.VoidAsync(voided.Id!.Value, new VoidSaleRequest("Wrong"), null)).Success);
        Assert.Equal((232m, -200m, 100m), (Bal("112"), Bal("711"), Bal("611")));

        var line = await _db.Set<PosSaleLine>().AsNoTracking().SingleAsync(l => l.SaleId == kept.Id);
        Assert.True((await _sales.ReturnAsync(new CreateReturnRequest(Guid.NewGuid(), kept.Id!.Value, [new ReturnLineRequest(line.Id, 1)], [], "Broken"))).Success);
        Assert.Equal((116m, -100m, -16m, 50m, 450m), (Bal("112"), Bal("711"), Bal("4433"), Bal("611"), Bal("261")));
        await AssertBooksBalance();
    }

    [Fact]
    public async Task InternalConsumptionIsAnExpenseAtCostWithoutRevenue()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        Assert.True((await Sell(cola, 3, [], type: 2)).Success);
        Assert.Equal((150m, 0m, 0m, 350m), (Bal("622"), Bal("711"), Bal("611"), Bal("261")));
        await AssertBooksBalance();
    }

    [Fact]
    public async Task ACardPaymentGoesToItsBankOrWaitsInPaymentClearing()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        var card = await Method("CARD");
        Assert.True((await Sell(cola, 1, [new PosPaymentRequest(card, 116, "1")])).Success);
        Assert.Equal(116m, Bal("133")); // no money account on the method yet

        var bank = new MoneyAccount("BCI", "BCI", MoneyAccountKind.Bank);
        _db.Add(bank);
        (await _db.Set<PaymentMethod>().SingleAsync(m => m.Id == card)).AccountId = bank.Id;
        await _db.SaveChangesAsync();
        var sale = await Sell(cola, 1, [new PosPaymentRequest(card, 116, "2")]);
        Assert.Equal((116m, 116m), (Bal("121"), Bal("133")));

        Assert.True((await _sales.VoidAsync(sale.Id!.Value, new VoidSaleRequest("Wrong"), null)).Success);
        Assert.Equal((0m, 116m), (Bal("121"), Bal("133")));
        await AssertBooksBalance();
    }

    [Fact]
    public async Task ShiftMovesAndAShortCountPostToTheirAccounts()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        var safe = new MoneyAccount("COFRE", "Cofre", MoneyAccountKind.Cash);
        _db.Add(safe);
        await _db.SaveChangesAsync();

        Assert.True((await _shifts.CashAsync(new CashMoveRequest(4, 500, null, null, "Change"))).Success); // from outside
        Assert.True((await Sell(cola, 2, [new PosPaymentRequest(await Method("CASH"), 232)])).Success);
        Assert.True((await _shifts.CashAsync(new CashMoveRequest(5, 200, safe.Id, null, "To the safe"))).Success); // paired: no counter
        Assert.True((await _shifts.CashAsync(new CashMoveRequest(6, 50, null, "Fuel", null))).Success);
        Assert.Equal((482m, 200m, -500m, 50m), (Bal("112"), Bal("111"), Bal("132"), Bal("621")));

        var shift = (await _db.Set<CashSession>().AsNoTracking().SingleAsync(s => s.Status == CashSessionStatus.Open)).Id;
        Assert.True((await _shifts.CloseAsync(shift, new CloseShiftRequest(480, "Coins missing"))).Success);
        Assert.Equal((480m, 2m), (Bal("112"), Bal("682")));
        await AssertBooksBalance();
    }

    [Fact]
    public async Task StockLossesAndCountsUseTheirOwnAccounts()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        var loss = await _docs.CreateAdjustmentAsync(new CreateAdjustmentRequest(_store.Id, Today, 0, "Broken", null,
            [new StockDocLine(cola.Id, 2, _un.Id, null, null, null, null)]), null);
        Assert.True(loss.Success, loss.ErrorMessage);
        Assert.Equal((100m, 400m), (Bal("681"), Bal("261")));
        await AssertBooksBalance();
    }

    [Fact]
    public async Task AManualJournalMustBalanceAndKeepOffControlAccounts()
    {
        var accounts = (await _acc.AccountsAsync("pt")).ToDictionary(a => a.Code, a => a.Id);
        var unbalanced = await _acc.CreateJournalAsync(new CreateJournalRequest(Today, "Capital", null, null,
            [new ManualJournalLine(accounts["121"], 1000, 0, null, null), new ManualJournalLine(accounts["51"], 0, 900, null, null)]));
        Assert.Equal("journal.unbalanced", unbalanced.ErrorCode);

        var control = await _acc.CreateJournalAsync(new CreateJournalRequest(Today, "Fix", null, null,
            [new ManualJournalLine(accounts["411"], 10, 0, null, null), new ManualJournalLine(accounts["788"], 0, 10, null, null)]));
        Assert.Equal("journal.account", control.ErrorCode);

        var ok = await _acc.CreateJournalAsync(new CreateJournalRequest(Today, "Capital", "ACTA 1", null,
            [new ManualJournalLine(accounts["121"], 1000, 0, null, null), new ManualJournalLine(accounts["51"], 0, 1000, null, null)]));
        Assert.True(ok.Success, ok.ErrorMessage);
        Assert.StartsWith("GEN", ok.Number);
        Assert.Equal(1000m, Bal("121"));

        var reversed = await _acc.ReverseAsync(ok.Id!.Value, new ReverseJournalRequest(null, "Typed twice"));
        Assert.True(reversed.Success);
        Assert.Equal(0m, Bal("121"));
        Assert.Equal("journal.reversed", (await _acc.ReverseAsync(ok.Id!.Value, new ReverseJournalRequest(null, "Again"))).ErrorCode);

        var ledger = (await _acc.LedgerAsync(accounts["121"], Today.AddDays(-1), Today, null, "en"))!;
        Assert.Equal((2, 0m), (ledger.Rows.Count, ledger.Closing));
        await AssertBooksBalance();
    }


    [Fact]
    public async Task ModeloAComesFromTheLedgerTaxLinesNetOfReturns()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        var cash = await Method("CASH");
        var sale = await Sell(cola, 3, [new PosPaymentRequest(cash, 348)]);
        var line = await _db.Set<PosSaleLine>().AsNoTracking().SingleAsync(l => l.SaleId == sale.Id);
        Assert.True((await _sales.ReturnAsync(new CreateReturnRequest(Guid.NewGuid(), sale.Id!.Value, [new ReturnLineRequest(line.Id, 1)], [], "Broken"))).Success);
        var voided = await Sell(cola, 1, [new PosPaymentRequest(cash, 116)]);
        Assert.True((await _sales.VoidAsync(voided.Id!.Value, new VoidSaleRequest("Wrong"), null)).Success);

        var vat = new VatService(_db, new FakeBranding());
        var summary = await vat.TaxSummaryAsync(Today.AddDays(-1), Today);
        var row = Assert.Single(summary.Rows);
        Assert.Equal((200m, 32m, 16m), (row.Base, row.Tax, row.RatePercent));

        // Deductible VAT is typed until purchases exist: 32 charged − 20 deductible = 12 to pay.
        var a = await vat.ModeloAAsync(new VatReturnRequest(Today.Year, Today.Month, true, F06: 20));
        Assert.Equal((200m, 32m, 200m, 20m, 32m, 12m, 0m, 12m), (a.Fields["01"], a.Fields["02"], a.Fields["11"], a.Fields["12"], a.Fields["13"], a.Fields["14"],
            a.Fields["15"], a.Fields["20"]));
        Assert.Equal(-Bal("4433"), a.Fields["02"]); // the return and the VAT account agree

        // More deductible than charged: a credit, part refunded, the rest carried forward.
        var credit = await vat.ModeloAAsync(new VatReturnRequest(Today.Year, Today.Month, true, F06: 50, F16: 10));
        Assert.Equal((0m, 18m, 10m, 8m, 8m), (credit.Fields["14"], credit.Fields["15"], credit.Fields["16"], credit.Fields["17"], credit.Fields["21"]));

        var pdf = await vat.ModeloAPrintAsync(new VatReturnRequest(Today.Year, Today.Month, true, F06: 20));
        Assert.True(pdf.Pdf.Length > 1000);
        Assert.True((await vat.TaxSummaryPrintAsync(Today.AddDays(-1), Today)).Pdf.Length > 1000);
    }

    [Fact]
    public async Task InvoicesComeFromSalesAndAreVoidedWithThem()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        var invoices = new InvoiceService(_db, new FakeNumbering(), new SystemClock(), new TillActor(Guid.NewGuid()), new FakeBranding());
        var customer = (await _customers.SaveAsync(null, new SaveCustomerRequest(null, "Hotel Polana", "400555666", null, null, "Av. Julius Nyerere", 0, 30, null, true, null))).Id!.Value;
        var journalsBefore = await _db.Set<Journal>().CountAsync();

        // Cash sale to the walk-in customer: an invoice needs a named customer.
        var cash = await Sell(cola, 1, [new PosPaymentRequest(await Method("CASH"), 116)]);
        journalsBefore = await _db.Set<Journal>().CountAsync();
        Assert.Equal("invoice.customer", (await invoices.IssueAsync(cash.Id!.Value, new IssueInvoiceRequest(null))).ErrorCode);
        var fr = await invoices.IssueAsync(cash.Id!.Value, new IssueInvoiceRequest(customer));
        Assert.True(fr.Success, fr.ErrorMessage);
        Assert.StartsWith("invoice_receipt", fr.Number);
        Assert.Equal(fr.Id, (await invoices.IssueAsync(cash.Id!.Value, new IssueInvoiceRequest(customer))).Id); // one per sale
        Assert.Equal(journalsBefore, await _db.Set<Journal>().CountAsync()); // an invoice posts nothing of its own

        var credit = await Sell(cola, 2, [], type: 1, customer: customer);
        var ft = (await invoices.IssueAsync(credit.Id!.Value, new IssueInvoiceRequest(null)))!;
        var dto = (await invoices.GetAsync(ft.Id!.Value))!;
        Assert.Equal((0, "Hotel Polana", "400555666", 232m), (dto.Kind, dto.CustomerName, dto.CustomerTaxNumber, dto.Total));
        Assert.NotNull(dto.DueDate);
        Assert.True((await invoices.PrintAsync(ft.Id!.Value, false))!.Pdf.Length > 1000);

        Assert.True((await _sales.VoidAsync(credit.Id!.Value, new VoidSaleRequest("Wrong customer"), Guid.NewGuid())).Success);
        Assert.Equal(1, (await invoices.GetAsync(ft.Id!.Value))!.Status);
        Assert.Equal(ft.Id, (await invoices.IssueAsync(credit.Id!.Value, new IssueInvoiceRequest(null))).Id); // the voided one, no new number

        // POS audit: the void with who did it and who approved it.
        var audit = await invoices.AuditAsync(Today, Today, null, (ids, _) => Task.FromResult<IReadOnlyDictionary<Guid, string>>(ids.ToDictionary(i => i, _ => "Ana")),
            (ids, _) => Task.FromResult<IReadOnlyDictionary<Guid, Guid>>(ids.ToDictionary(i => i, _ => Guid.NewGuid())));
        var v = Assert.Single(audit, a => a.Kind == "void");
        Assert.Equal((credit.Number, "Wrong customer", "Ana"), (v.Number, v.Reason, v.Approver));
    }

    [Fact]
    public async Task PeriodsLockPostingAndTheYearClosesToRetainedEarnings()
    {
        var fiscal = new FiscalService(_db, new SystemClock(), new TillActor(Guid.NewGuid()));
        var start = new DateOnly(Today.Year, 1, 1);
        Assert.True((await fiscal.CreateYearAsync(new CreateFiscalYearRequest(start))).Success);
        Assert.Equal("fiscal.overlap", (await fiscal.CreateYearAsync(new CreateFiscalYearRequest(start.AddMonths(6)))).ErrorCode);
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        Assert.True((await Sell(cola, 2, [new PosPaymentRequest(await Method("CASH"), 232)])).Success);

        var year = (await fiscal.YearsAsync()).Single(y => y.StartDate == start);
        var thisMonth = year.Periods.Single(p => p.StartDate <= Today && p.EndDate >= Today);
        var accounts = (await _acc.AccountsAsync("pt")).ToDictionary(a => a.Code, a => a.Id);
        CreateJournalRequest Capital(decimal amount) => new(Today, "Capital", null, null,
            [new ManualJournalLine(accounts["121"], amount, 0, null, null), new ManualJournalLine(accounts["51"], 0, amount, null, null)]);

        // Soft lock: an ordinary journal is refused, one with the override goes in.
        Assert.True((await fiscal.SetPeriodAsync(thisMonth.Id, new SetPeriodStatusRequest(1))).Success);
        await Assert.ThrowsAsync<PeriodLockedException>(() => _acc.CreateJournalAsync(Capital(100)));
        _db.ChangeTracker.Clear();
        Assert.True((await _acc.CreateJournalAsync(Capital(100), canOverrideLocks: true)).Success);

        // Closed: even the till can't sell on that date.
        Assert.True((await fiscal.SetPeriodAsync(thisMonth.Id, new SetPeriodStatusRequest(2))).Success);
        var cashId = await Method("CASH");
        await Assert.ThrowsAsync<PeriodLockedException>(() => Sell(cola, 1, [new PosPaymentRequest(cashId, 116)]));
        _db.ChangeTracker.Clear();
        Assert.True((await fiscal.SetPeriodAsync(thisMonth.Id, new SetPeriodStatusRequest(0))).Success);

        // Year end: result (200 sales − 100 cost) to retained earnings; income and expense at zero; next year created.
        var closed = await fiscal.CloseYearAsync(year.Id);
        Assert.True(closed.Success, closed.ErrorMessage);
        Assert.StartsWith("CLS", closed.Number);
        Assert.Equal((0m, 0m, -100m), (Bal("711"), Bal("611"), Bal("592")));
        Assert.Equal((232m, 100m, 400m), (Bal("112"), Bal("121"), Bal("261"))); // balance-sheet accounts untouched
        var years = await fiscal.YearsAsync();
        Assert.Equal(2, years.Count);
        Assert.All(years.Single(y => y.Id == year.Id).Periods, p => Assert.Equal(2, p.Status));
        Assert.Equal("fiscal.year_closed", (await fiscal.SetPeriodAsync(thisMonth.Id, new SetPeriodStatusRequest(0))).ErrorCode);
        Assert.True((await _acc.TrialBalanceAsync(start, Today, null, "en")).Balanced);

        // Reopen: the closing is reversed; the months are soft-locked.
        Assert.True((await fiscal.ReopenYearAsync(year.Id)).Success);
        Assert.Equal((-200m, 100m, 0m), (Bal("711"), Bal("611"), Bal("592")));
        Assert.All((await fiscal.YearsAsync()).Single(y => y.Id == year.Id).Periods, p => Assert.Equal(1, p.Status));
    }

    [Fact]
    public async Task TheStatementsTieToTheLedger()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);                                                       // 261 500 / 428 500
        Assert.True((await Sell(cola, 2, [new PosPaymentRequest(await Method("CASH"), 232)])).Success); // cash 232, sales 200, VAT 32, cost 100
        var customer = (await _customers.SaveAsync(null, new SaveCustomerRequest(null, "Hotel Polana", null, null, null, null, 0, 0, null, true, null))).Id!.Value;
        Assert.True((await Sell(cola, 1, [], type: 1, customer: customer)).Success);        // 411 116, sales 100, VAT 16, cost 50
        var accounts = (await _acc.AccountsAsync("pt")).ToDictionary(a => a.Code, a => a.Id);
        Assert.True((await _acc.CreateJournalAsync(new CreateJournalRequest(Today, "Capital", null, null,
            [new ManualJournalLine(accounts["121"], 1000, 0, null, null), new ManualJournalLine(accounts["51"], 0, 1000, null, null)]))).Success);

        var statements = new StatementsService(_db, _acc, new FakeBranding());
        var bs = await statements.BalanceSheetAsync(Today, null, "en");
        var totalAssets = bs.Rows.Single(r => r.Label == "Total assets").Values[0];
        var totalClaims = bs.Rows.Single(r => r.Label == "Total equity and liabilities").Values[0];
        Assert.Equal(232m + 116m + 1000m + 350m, totalAssets);
        Assert.Equal(totalAssets, totalClaims);
        Assert.Equal(150m, bs.Rows.Single(r => r.Label.StartsWith("Result of the period", StringComparison.Ordinal)).Values[0]);
        Assert.Contains(bs.Rows, r => r.Code == "11" && r.Level == 1); // grouped by the account tree

        var pnl = await statements.ProfitAndLossAsync(Today.AddDays(-1), Today, null, compare: true, "en");
        Assert.Equal((300m, 150m), (pnl.Rows.Single(r => r.Label == "Total income").Values[0]!.Value, pnl.Rows.Single(r => r.Label == "Total expenses").Values[0]!.Value));
        Assert.Equal((150m, 0m), (pnl.Rows.Single(r => r.Label == "Net result").Values[0]!.Value, pnl.Rows.Single(r => r.Label == "Net result").Values[1]!.Value));

        var cash = await statements.CashFlowAsync(Today, Today, "en");
        Assert.Equal(232m, cash.Rows.Single(r => r.Label == "Cash at the end").Values[0]);

        var ageing = await statements.AgeingAsync(receivable: true, Today.AddDays(45), "en");
        var hotel = ageing.Rows.Single(r => r.Label == "Hotel Polana");
        Assert.Equal((116m, 116m), (hotel.Values[2]!.Value, hotel.Values[5]!.Value)); // due at once → 31–60 days late after 45 days

        foreach (var report in new[] { bs, pnl, cash, ageing })
        {
            Assert.True((await statements.PrintAsync(report)).Pdf.Length > 1000);
        }

        var journal = await _db.Set<Journal>().AsNoTracking().FirstAsync(j => j.SourceType == "manual");
        Assert.True((await statements.JournalVoucherAsync(journal.Id, "en"))!.Pdf.Length > 1000);
    }

    [Fact]
    public async Task VatIsSettledOnceAndABankStatementReconciles()
    {
        var cola = NewProduct("Coca Cola", 116);
        await Receive(cola, 10, 50);
        Assert.True((await Sell(cola, 2, [new PosPaymentRequest(await Method("CASH"), 232)])).Success);
        var rec = new ReconciliationService(_db, new SystemClock(), new TillActor(Guid.NewGuid()));

        // VAT: 32 charged moves to the settlement account; the return still reports it.
        var settled = await rec.SettleVatAsync(new VatSettlementRequest(Today.Year, Today.Month));
        Assert.True(settled.Success, settled.ErrorMessage);
        Assert.Equal((0m, -32m), (Bal("4433"), Bal("4435")));
        Assert.Equal("vat.settled", (await rec.SettleVatAsync(new VatSettlementRequest(Today.Year, Today.Month))).ErrorCode);
        Assert.Equal(32m, (await new VatService(_db, new FakeBranding()).ModeloAAsync(new VatReturnRequest(Today.Year, Today.Month, true))).Fields["02"]);

        // Bank: 1000 in and 200 out in the books; the statement also has a 15 fee not booked yet.
        var accounts = (await _acc.AccountsAsync("pt")).ToDictionary(a => a.Code, a => a.Id);
        Assert.True((await _acc.CreateJournalAsync(new CreateJournalRequest(Today, "Capital", null, null,
            [new ManualJournalLine(accounts["121"], 1000, 0, null, null), new ManualJournalLine(accounts["51"], 0, 1000, null, null)]))).Success);
        Assert.True((await _acc.CreateJournalAsync(new CreateJournalRequest(Today, "Renda", null, null,
            [new ManualJournalLine(accounts["688"], 200, 0, null, null), new ManualJournalLine(accounts["121"], 0, 200, null, null)]))).Success);
        var csv = $"Data;Descrição;Valor\n{Today:dd/MM/yyyy};Depósito capital;1 000,00\n{Today.AddDays(1):dd/MM/yyyy};Renda;-200,00\n{Today.AddDays(1):dd/MM/yyyy};Comissão;-15,00";
        var imported = await rec.ImportAsync(new ImportStatementRequest(accounts["121"], csv, 0, null, 785, "extrato.csv"));
        Assert.True(imported.Success, imported.ErrorMessage);
        var r = (await rec.ReconciliationAsync(imported.Id!.Value))!;
        Assert.Equal((3, 2, 800m, -15m), (r.Statement.Lines, r.Statement.Matched, r.LedgerBalance, r.Difference));
        var fee = r.Lines.Single(l => l.MatchedJournalLineId is null);
        Assert.Equal(-15m, fee.Amount);

        // Book the fee, match it by hand: fully reconciled.
        var feeJournal = await _acc.CreateJournalAsync(new CreateJournalRequest(Today.AddDays(1), "Comissão bancária", null, null,
            [new ManualJournalLine(accounts["688"], 15, 0, null, null), new ManualJournalLine(accounts["121"], 0, 15, null, null)]));
        var ledgerLine = (await rec.ReconciliationAsync(imported.Id!.Value))!.OpenLedger.Single(o => o.Amount == -15);
        Assert.Equal("bank.amount", (await rec.MatchAsync(r.Lines.First(l => l.Amount == 1000).Id, new MatchLineRequest(ledgerLine.JournalLineId))).ErrorCode);
        Assert.True((await rec.MatchAsync(fee.Id, new MatchLineRequest(ledgerLine.JournalLineId))).Success);
        var done = (await rec.ReconciliationAsync(imported.Id!.Value))!;
        Assert.Equal((3, 0m), (done.Statement.Matched, done.Difference));
        Assert.Equal("bank.file", (await rec.ImportAsync(new ImportStatementRequest(accounts["121"], "h\nnot a date;x;1", 0, null, 0, null))).ErrorCode);
    }

    [Fact]
    public async Task RecurringJournalsCatchUpImportsReportDuplicatesAndBudgetsCompare()
    {
        var recurring = new RecurringService(_db, _acc, new SystemClock());
        var accounts = (await _acc.AccountsAsync("pt")).ToDictionary(a => a.Code, a => a.Id);

        // Rent 5000 a month since two months ago: three journals now, the next one next month.
        var start = Today.AddMonths(-2);
        Assert.True((await recurring.SaveTemplateAsync(null, new SaveRecurringJournalRequest("Renda da loja", "RENDA", 0, start, null, null, true,
            [new ManualJournalLine(accounts["688"], 5000, 0, null, null), new ManualJournalLine(accounts["121"], 0, 5000, null, null)]))).Success);
        var run = await recurring.RunDueAsync();
        Assert.Equal((3, 0), (run.Created, run.Errors.Count));
        Assert.Equal(15000m, Bal("688"));
        Assert.Equal(start.AddMonths(3), (await recurring.TemplatesAsync())[0].NextDate);
        Assert.Equal(0, (await recurring.RunDueAsync()).Created); // nothing due again

        // Import: two journals; a wrong one is refused alone; importing again only reports duplicates.
        var csv = "data;ref;descrição;conta;débito;crédito\n" +
                  $"{Today:dd/MM/yyyy};IMP-1;Capital;121;1 000,00;\n{Today:dd/MM/yyyy};IMP-1;Capital;51;;1 000,00\n" +
                  $"{Today:dd/MM/yyyy};IMP-2;Água;688;150;\n{Today:dd/MM/yyyy};IMP-2;Água;121;;150\n" +
                  $"{Today:dd/MM/yyyy};IMP-3;Errado;688;10;\n{Today:dd/MM/yyyy};IMP-3;Errado;121;;9";
        var first = await recurring.ImportAsync(new ImportJournalsRequest(csv, null));
        Assert.Equal((6, 2, 0, 1), (first.Rows, first.Created, first.Duplicates.Count, first.Errors.Count));
        Assert.StartsWith("IMP-3", first.Errors[0], StringComparison.Ordinal);
        var again = await recurring.ImportAsync(new ImportJournalsRequest(csv, null));
        Assert.Equal((0, 2), (again.Created, again.Duplicates.Count));
        Assert.Equal(15150m, Bal("688"));

        // Budget 6000 a month for rent vs the 5000 actually booked this month.
        var months = Enumerable.Repeat(6000m, 12).ToList();
        Assert.True((await recurring.SaveBudgetAsync(new SaveBudgetRequest(accounts["688"], null, Today.Year, months))).Success);
        Assert.Equal("budget.invalid", (await recurring.SaveBudgetAsync(new SaveBudgetRequest(accounts["121"], null, Today.Year, months))).ErrorCode);
        var budget = (await recurring.BudgetsAsync(Today.Year, null, "pt")).Single(b => b.Month == Today.Month);
        Assert.Equal((6000m, 5150m), (budget.Amount, budget.Actual));
    }

    [Fact]
    public async Task KitchenProductionTurnsIngredientsIntoAPreparedItemAtTheirCost()
    {
        var tomato = NewProduct("Tomate", 0);
        await Receive(tomato, 10, 20);                                     // 261: 200
        var sauce = new Product(ProductKind.StockItem, "MOLHO", "Molho de tomate", _un.Id) { TrackStock = true };
        _db.Add(sauce);
        var recipe = new Recipe(sauce.Id, Guid.Empty, 1, 10, _un.Id) { Status = RecipeStatus.Approved };
        _db.AddRange(recipe, new RecipeLine(recipe.Id, tomato.Id, 2, _un.Id) { LossPct = 10 });
        await _db.SaveChangesAsync();
        var clock = new SystemClock();
        var actor = new TillActor(Guid.NewGuid());
        var stock = new StockService(_db, clock, actor);
        var production = new ProductionService(_db, stock, new StockGateway(_db, stock, new ConsumptionResolver(_db, new UnitConverter(_db))),
            new ConsumptionResolver(_db, new UnitConverter(_db)), new UnitConverter(_db), new FakeNumbering(), clock, new FakeBranding());

        // 20 portions of sauce = 2 recipes × 2 tomatoes × 1.1 (loss) = 4.4 tomatoes.
        var order = await production.CreateAsync(new CreateProductionOrderRequest(sauce.Id, null, 20, _store.Id, null, null));
        Assert.True(order.Success, order.ErrorMessage);
        var dto = (await production.GetAsync(order.Id!.Value))!;
        Assert.Equal(4.4m, Assert.Single(dto.Ingredients).Qty);
        Assert.True((await production.StartAsync(order.Id!.Value)).Success);
        Assert.Equal((5.6m, 88m, 112m), (OnHand(tomato), Bal("611"), Bal("261")));

        // 18 came out (90 % yield): the sauce costs 88 ÷ 18; production nets to zero in the books.
        Assert.True((await production.CompleteAsync(order.Id!.Value, new CompleteProductionRequest(18, null, Today.AddDays(3)))).Success);
        Assert.Equal((18m, 0m, 200m), (OnHand(sauce), Bal("611"), Bal("261")));
        var report = Assert.Single(await production.ReportAsync(Today, Today));
        Assert.Equal((88m, 4.8889m, 90m), (report.Cost, report.UnitCost, report.YieldPct));
        Assert.True((await production.SheetAsync(order.Id!.Value))!.Pdf.Length > 1000);

        // A cancelled started order gives the tomatoes back.
        var second = await production.CreateAsync(new CreateProductionOrderRequest(sauce.Id, null, 10, _store.Id, null, null));
        Assert.True((await production.StartAsync(second.Id!.Value)).Success);
        Assert.True((await production.CancelAsync(second.Id!.Value)).Success);
        Assert.Equal(5.6m, OnHand(tomato));

        // Plan: 50 guests × 0.4 + 5 = 25 portions; orders made once.
        var plan = await production.SavePlanAsync(new SaveProductionPlanRequest(Today.AddDays(1), _store.Id, 50, null, [new SavePlanLine(sauce.Id, 0.4m, 5)]));
        Assert.True(plan.Success);
        Assert.True((await production.CreateOrdersAsync(plan.Id!.Value)).Success);
        Assert.True((await production.CreateOrdersAsync(plan.Id!.Value)).Success);
        var p = (await production.PlanAsync(Today.AddDays(1), _store.Id))!;
        Assert.Equal((25m, 1), (p.Lines[0].Qty, p.OrdersCreated));
        Assert.True((await _acc.TrialBalanceAsync(Today.AddDays(-1), Today, null, "en")).Balanced);
    }

    [Fact]
    public async Task CostControlBandsADishByItsFoodCostAndRaisesAnAlert()
    {
        var tomato = NewProduct("Tomate", 0);
        await Receive(tomato, 10, 20);                                     // 20 per tomato
        // 1 recipe = 10 portions from 2 tomatoes (+10 % loss) = 44 → 4.40 a portion.
        var sauce = new Product(ProductKind.Composite, "MOLHO", "Molho de tomate", _un.Id) { SalePrice = 17.40m, PriceIncludesTax = true };
        var soup = new Product(ProductKind.Composite, "SOPA", "Sopa", _un.Id) { SalePrice = 11.60m, PriceIncludesTax = true };
        _db.AddRange(sauce, soup, new ProductTax(sauce.Id, _vat), new ProductTax(soup.Id, _vat));
        foreach (var dish in new[] { sauce, soup })
        {
            var r = new Recipe(dish.Id, Guid.Empty, 1, 10, _un.Id) { Status = RecipeStatus.Approved };
            _db.AddRange(r, new RecipeLine(r.Id, tomato.Id, 2, _un.Id) { LossPct = 10 });
        }

        await _db.SaveChangesAsync();
        var cost = new CostControlService(_db, new UnitConverter(_db), new Vat16(_vat));
        var all = await cost.DishesAsync(null, false);

        // Sauce: 17.40 incl. 16 % = 15.00 net → 4.40 / 15 = 29.3 % (good). Soup: 10.00 net → 44 % (very bad, alert).
        var s = all.Single(d => d.Name == "Molho de tomate");
        Assert.Equal((15m, 4.4m, 29.3m, FoodCostBands.Good, false), (s.NetPrice, s.PortionCost, s.FoodCostPct, s.Band, s.IsAlert));
        var p = all.Single(d => d.Name == "Sopa");
        Assert.Equal((44m, FoodCostBands.VeryBad, true), (p.FoodCostPct, p.Band, p.IsAlert));
        Assert.Equal("Sopa", Assert.Single(await cost.DishesAsync(null, true)).Name);
        Assert.Equal("Molho de tomate", Assert.Single(await cost.DishesAsync("molho", false)).Name);
    }

    [Fact]
    public async Task ADailySpecialSellsOnItsDayAtItsPriceAndTakesTheDishIngredients()
    {
        var Day = DateOnly.FromDateTime(DateTime.Now); // the shop's date (the POS shows the specials of the server's local day)
        var tomato = NewProduct("Tomate", 0);
        var fish = NewProduct("Peixe", 0);
        await Receive(tomato, 10, 20);
        await Receive(fish, 5, 100);
        var sauce = new Product(ProductKind.Composite, "MOLHO", "Molho de tomate", _un.Id) { SalePrice = 50, PriceIncludesTax = true, ShowOnPos = true };
        _db.AddRange(sauce, new ProductTax(sauce.Id, _vat));
        var r = new Recipe(sauce.Id, Guid.Empty, 1, 1, _un.Id) { Status = RecipeStatus.Approved };
        _db.AddRange(r, new RecipeLine(r.Id, tomato.Id, 2, _un.Id));
        await _db.SaveChangesAsync();
        var specials = new DailySpecialService(_db, new SystemClock(), new TillActor(Guid.NewGuid()));
        var directory = new ProductDirectory(new ProductService(_db, new FakeNumbering(), new Vat16(_vat), new SystemClock()), _db);

        // Plate of the day from the menu dish at 34.80 (the menu dish keeps its 50), and boiled fish made up on the spot.
        var made = await specials.CreateFromDishAsync(new CreateSpecialRequest(Day, sauce.Id, 34.80m, 20, null));
        Assert.True(made.Success, made.ErrorMessage);
        var spot = await specials.CreateOnTheSpotAsync(new CreateOnTheSpotRequest(Day, "Peixe cozido", 116, 1, _un.Id, null, 1, [_vat],
            [new SpecialIngredient(fish.Id, 1, _un.Id)], "Cliente pediu"));
        Assert.True(spot.Success, spot.ErrorMessage);
        await specials.CreateFromDishAsync(new CreateSpecialRequest(Day.AddDays(1), sauce.Id, 30, 20, null));

        var list = await specials.ListAsync(Day, Day);
        Assert.Equal(2, list.Count);
        var special = list.Single(s => s.Kind == 0);
        Assert.Equal(("Molho de tomate", "Molho de tomate", 34.80m), (special.Name, special.Source, special.Price));

        // On the POS today: under the specials category; tomorrow's special is not there yet.
        var catalog = await directory.PosCatalogAsync();
        var onPos = catalog.Products.Where(p => p.CategoryId == DailySpecialApi.CategoryId).ToList();
        Assert.Equal(2, onPos.Count);
        Assert.Equal(DailySpecialApi.CategoryId, catalog.Categories[0].Id);
        Assert.Contains(catalog.Products, p => p.Id == sauce.Id && p.Price == 50);

        var dish = await _db.Set<Product>().SingleAsync(p => p.Id == special.ProductId);
        Assert.True((await Sell(dish, 2, [new PosPaymentRequest(await Method("CASH"), 69.60m)])).Success);
        var boiled = await _db.Set<Product>().SingleAsync(p => p.Name == "Peixe cozido");
        Assert.True((await Sell(boiled, 1, [new PosPaymentRequest(await Method("CASH"), 116)])).Success);
        Assert.Equal((6m, 4m), (OnHand(tomato), OnHand(fish)));

        Assert.True((await specials.CancelAsync(special.Id)).Success);
        Assert.DoesNotContain((await directory.PosCatalogAsync()).Products, p => p.Id == special.ProductId);
        await AssertBooksBalance();
    }

    [Fact]
    public async Task ABuffetIsMadeForItsCoversAndClosedWithUsedLeftoverAndWaste()
    {
        var tomato = NewProduct("Tomate", 0);
        var bread = NewProduct("Pao", 0);
        await Receive(tomato, 10, 20);
        await Receive(bread, 60, 5);
        var sauce = new Product(ProductKind.StockItem, "MOLHO", "Molho de tomate", _un.Id) { TrackStock = true };
        _db.Add(sauce);
        var recipe = new Recipe(sauce.Id, Guid.Empty, 1, 10, _un.Id) { Status = RecipeStatus.Approved };
        _db.AddRange(recipe, new RecipeLine(recipe.Id, tomato.Id, 2, _un.Id));
        await _db.SaveChangesAsync();
        var clock = new SystemClock();
        var stock = new StockService(_db, clock, new TillActor(Guid.NewGuid()));
        var units = new UnitConverter(_db);
        var production = new ProductionService(_db, stock, new StockGateway(_db, stock, new ConsumptionResolver(_db, units)), new ConsumptionResolver(_db, units), units,
            new FakeNumbering(), clock, new FakeBranding());
        var buffets = new BuffetService(_db, stock, production, new FakeNumbering(), clock);

        // 50 covers: sauce 0.2 a cover = 10 (made from 2 tomatoes), bread 1 a cover = 50 (served as it is).
        var saved = await buffets.SaveAsync(null, new SaveBuffetRequest(Today, "Almoço", _store.Id, 50, 500, null,
            [new SaveBuffetLine(sauce.Id, 0.2m, 0), new SaveBuffetLine(bread.Id, 1, 0)]));
        Assert.True(saved.Success, saved.ErrorMessage);
        var id = saved.Id!.Value;
        Assert.Equal([10m, 50m], (await buffets.GetAsync(id))!.Lines.Select(l => l.PlannedQty));
        Assert.True((await buffets.PrepareAsync(id)).Success);
        Assert.Equal((10m, 8m, 60m), (OnHand(sauce), OnHand(tomato), OnHand(bread)));
        Assert.Equal("buffet.state", (await buffets.CancelAsync(id)).ErrorCode);

        var lines = (await buffets.GetAsync(id))!.Lines;
        var sauceLine = lines.Single(l => l.ProductId == sauce.Id).Id;
        var breadLine = lines.Single(l => l.ProductId == bread.Id).Id;
        Assert.Equal("buffet.reconcile", (await buffets.CloseAsync(id, new CloseBuffetRequest(
            [new CloseBuffetLine(sauceLine, 7, 2, 0), new CloseBuffetLine(breadLine, 45, 5, 0)], null))).ErrorCode);
        var closed = await buffets.CloseAsync(id, new CloseBuffetRequest(
            [new CloseBuffetLine(sauceLine, 7, 2, 1), new CloseBuffetLine(breadLine, 45, 5, 0)], "Molho guardado a 4 °C"));
        Assert.True(closed.Success, closed.ErrorMessage);

        // Leftovers stay: 2 sauce, 15 bread (5 left + the 10 never taken out).
        Assert.Equal((2m, 15m), (OnHand(sauce), OnHand(bread)));
        var dto = (await buffets.GetAsync(id))!;
        Assert.Equal((2, "Molho guardado a 4 °C"), (dto.Status, dto.FoodSafetyNote));
        await AssertBooksBalance();
    }

    [Fact]
    public async Task AnAssetIsAcquiredDepreciatedForTwelveMonthsAndSoldWithAGain()
    {
        var assets = new FixedAssetService(_db, new SystemClock(), new TillActor(Guid.NewGuid()), new FakeNumbering());
        await assets.EnsureDefaultsAsync();
        var equipment = (await assets.CategoriesAsync()).Single(c => c.Code == "EQUIP");
        var bank = _db.Set<LedgerAccount>().Single(a => a.Code == "121").Id;
        var start = new DateOnly(2026, 1, 15);

        // A kitchen oven: 24 000 over 24 months, nothing left at the end → 1 000 a month from February.
        var saved = await assets.SaveAsync(null, new SaveAssetRequest("Forno industrial", equipment.Id, "SN-1", null, null, null, start, 24_000, 0, 24, null));
        Assert.True(saved.Success, saved.ErrorMessage);
        var id = saved.Id!.Value;
        Assert.True((await assets.AcquireAsync(id, new AcquireAssetRequest(null))).Success);
        Assert.Equal((24_000m, -24_000m), (Bal("323"), Bal("426")));
        Assert.Equal("asset.state", (await assets.SaveAsync(id, new SaveAssetRequest("x", equipment.Id, null, null, null, null, start, 1, 0, 1, null))).ErrorCode);

        Assert.Equal("asset.run_empty", (await assets.RunAsync(new DepreciationRunRequest(new DateOnly(2026, 1, 31)))).ErrorCode); // starts in February
        Assert.Equal("asset.run_order", (await assets.RunAsync(new DepreciationRunRequest(new DateOnly(2026, 3, 1)))).ErrorCode);
        for (var m = 0; m < 12; m++)
        {
            var run = await assets.RunAsync(new DepreciationRunRequest(new DateOnly(2026, 2, 1).AddMonths(m)));
            Assert.True(run.Success, run.ErrorMessage);
        }

        Assert.Equal("asset.run_done", (await assets.RunAsync(new DepreciationRunRequest(new DateOnly(2026, 2, 10)))).ErrorCode);
        var detail = (await assets.GetAsync(id))!;
        Assert.Equal((12_000m, 12_000m), (detail.Asset.Accumulated, detail.Asset.BookValue));
        Assert.Equal(24, detail.Schedule.Count);
        Assert.Equal(12, detail.Schedule.Count(s => s.Posted));
        Assert.Equal((12_000m, -12_000m), (Bal("662"), Bal("382")));
        Assert.Equal(12, (await assets.RunsAsync()).Count);

        // Moved to the restaurant kitchen, then sold for 15 000 → 3 000 gain; cost and depreciation leave the books.
        var kitchen = await assets.SaveLocationAsync(null, new SaveAssetLocationRequest("Cozinha", null, true));
        Assert.True((await assets.AddEventAsync(id, new AssetEventRequest(0, new DateOnly(2026, 6, 1), kitchen.Id, null, 0, "Mudou de sala"))).Success);
        Assert.Equal("Cozinha", (await assets.GetAsync(id))!.Asset.Location);
        var sold = await assets.DisposeAsync(id, new DisposeAssetRequest(new DateOnly(2027, 2, 5), 15_000, bank, "Vendido"));
        Assert.True(sold.Success, sold.ErrorMessage);
        Assert.Equal((0m, 0m, -3_000m, 15_000m), (Bal("323"), Bal("382"), Bal("784"), Bal("121")));
        Assert.Equal(2, (await assets.GetAsync(id))!.Asset.Status);
        Assert.Equal("asset.state", (await assets.DisposeAsync(id, new DisposeAssetRequest(new DateOnly(2027, 3, 1), 0, null, null))).ErrorCode);
        Assert.True((await _acc.TrialBalanceAsync(new DateOnly(2026, 1, 1), new DateOnly(2027, 12, 31), null, "en")).Balanced);
    }

    [Fact]
    public async Task CostCentresTagBranchPostingsAllocateRentAndCompareWithAnApprovedBudget()
    {
        var clock = new SystemClock();
        var me = new CostCentreService(_db, clock, new TillActor(Guid.NewGuid()));
        var boss = new CostCentreService(_db, clock, new TillActor(Guid.NewGuid()));
        var shop = (await me.SaveCentreAsync(null, new SaveCostCentreRequest("LOJA", "Loja", null, _branch, null, true))).Id!.Value;
        var kitchen = (await me.SaveCentreAsync(null, new SaveCostCentreRequest("COZ", "Cozinha", null, null, null, true))).Id!.Value;
        Guid Account(string code) => _db.Set<LedgerAccount>().Single(a => a.Code == code).Id;

        // A POS sale in the branch: its sales line is tagged with the branch's cost centre on its own.
        var cola = NewProduct("Cola", 116);
        await Receive(cola, 10, 50);
        Assert.True((await Sell(cola, 1, [new PosPaymentRequest(await Method("CASH"), 116)])).Success);
        var sales = Account("711");
        Assert.Equal(-100m, _db.Set<JournalLine>().AsNoTracking().Where(l => l.AccountId == sales && l.CostCentreId == shop).AsEnumerable().Sum(l => l.Debit - l.Credit));

        // Rent of 10 000 booked without a cost centre, spread 60 % kitchen / 40 % shop.
        Assert.True((await _acc.CreateJournalAsync(new CreateJournalRequest(Today, "Renda", null, null,
            [new ManualJournalLine(Account("688"), 10_000, 0, null, null), new ManualJournalLine(Account("121"), 0, 10_000, null, null)], false))).Success);
        var rent = await me.SaveTemplateAsync(null, new SaveAllocationTemplateRequest("Renda", Account("688"), null, true,
            [new AllocationTargetInput(kitchen, 60), new AllocationTargetInput(shop, 40)]));
        Assert.True(rent.Success, rent.ErrorMessage);
        Assert.Equal("cc.template", (await me.SaveTemplateAsync(null, new SaveAllocationTemplateRequest("Má", Account("688"), null, true,
            [new AllocationTargetInput(kitchen, 60)]))).ErrorCode); // must add up to 100
        Assert.True((await me.RunAsync(rent.Id!.Value, new RunAllocationRequest(Today))).Success);
        Assert.Equal("cc.run_done", (await me.RunAsync(rent.Id!.Value, new RunAllocationRequest(Today))).ErrorCode);

        // Kitchen budget: 5 000 expense this month; submitted by me, approved by someone else.
        var months = Enumerable.Repeat(0m, 12).ToArray();
        months[Today.Month - 1] = 5000;
        Assert.True((await me.SaveBudgetAsync(kitchen, new SaveCostBudgetRequest(Today.Year, [new CostBudgetLineInput(Account("688"), months)]))).Success);
        Assert.True((await me.SubmitBudgetAsync(kitchen, Today.Year)).Success);
        Assert.Equal("cc.budget_self", (await me.DecideBudgetAsync(kitchen, new CostBudgetDecisionRequest(Today.Year, true, null))).ErrorCode);
        Assert.True((await boss.DecideBudgetAsync(kitchen, new CostBudgetDecisionRequest(Today.Year, true, null))).Success);
        var budget = (await me.BudgetAsync(kitchen, Today.Year))!;
        Assert.Equal((2, 5000m, 6000m), (budget.Status, budget.Lines.Single().Total, budget.Lines.Single().ActualTotal));

        var monthStart = new DateOnly(Today.Year, Today.Month, 1);
        var report = await me.ReportAsync(monthStart, monthStart.AddMonths(1).AddDays(-1)); // allocations are dated the month end
        var k = report.Single(r => r.Code == "COZ");
        Assert.Equal((0m, 6000m, -6000m, -5000m, -1000m), (k.Income, k.Expense, k.Result, k.Budget, k.Variance));
        var s = report.Single(r => r.Code == "LOJA");
        Assert.Equal((100m, 4050m), (s.Income, s.Expense)); // 40 % of the rent + the cola's cost of goods sold
        await AssertBooksBalance();
    }

    [Fact]
    public async Task ExistingAssetsAreImportedWithTheirDepreciationAndPrinted()
    {
        var assets = new FixedAssetService(_db, new SystemClock(), new TillActor(Guid.NewGuid()), new FakeNumbering());
        await assets.EnsureDefaultsAsync();
        var asOf = new DateOnly(2026, 6, 30);
        // A van bought for 600 000, 240 000 already depreciated, 24 months left → 15 000 a month; a bad row is reported.
        var result = await assets.ImportAsync(new ImportAssetsRequest(asOf,
        [
            new ImportAssetRow("Carrinha Toyota", "VIAT", "MMA-123", "Garagem", new DateOnly(2024, 6, 1), 600_000, 0, 240_000, 24),
            new ImportAssetRow("Mesa", "NOPE", null, null, new DateOnly(2025, 1, 1), 5_000, 0, 0, 12),
        ]));
        Assert.Equal((1, 1), (result.Imported, result.Errors.Count));
        Assert.Equal((600_000m, -240_000m, -360_000m), (Bal("324"), Bal("382"), Bal("591")));
        var van = Assert.Single(await assets.ListAsync(null, null, "Toyota"));
        Assert.Equal((15_000m, 360_000m, "Garagem", 1), (van.Monthly, van.BookValue, van.Location, van.Status));
        Assert.True((await assets.RunAsync(new DepreciationRunRequest(new DateOnly(2026, 7, 1)))).Success);
        Assert.Equal(255_000m, (await assets.GetAsync(van.Id))!.Asset.Accumulated);
        Assert.Equal(24, (await assets.GetAsync(van.Id))!.Schedule.Count);

        var prints = new AssetPrints(_db, assets, new FakeBranding());
        Assert.True((await prints.RegisterAsync(new DateOnly(2026, 7, 31))).Pdf.Length > 1000);
        Assert.True((await prints.ScheduleAsync(van.Id))!.Pdf.Length > 1000);
        Assert.Single((await prints.TagsAsync([van.Id]))!.Pages);
        await AssertBooksBalance();
    }

    [Fact]
    public async Task AMappingOverrideSendsACategorysSalesToItsOwnAccount()
    {
        var food = new Category("Restaurante", null);
        _db.Add(food);
        await _db.SaveChangesAsync();
        var prato = NewProduct("Prato do dia", 116);
        prato.CategoryId = food.Id;
        await _db.SaveChangesAsync();
        await Receive(prato, 5, 40);
        var accounts = (await _acc.AccountsAsync("pt")).ToDictionary(a => a.Code, a => a.Id);
        Assert.Equal("mapping.account", (await _acc.SaveMappingAsync(new SaveMappingRequest(MappingKeys.SalesRevenue, MappingScopes.Category, food.Id, accounts["71"]))).ErrorCode);
        Assert.True((await _acc.SaveMappingAsync(new SaveMappingRequest(MappingKeys.SalesRevenue, MappingScopes.Category, food.Id, accounts["712"]))).Success);
        Assert.Equal("mapping.required", (await _acc.SaveMappingAsync(new SaveMappingRequest(MappingKeys.SalesRevenue, null, null, null))).ErrorCode);

        Assert.True((await Sell(prato, 1, [new PosPaymentRequest(await Method("CASH"), 116)])).Success);
        Assert.Equal((-100m, 0m), (Bal("712"), Bal("711")));
        await AssertBooksBalance();
    }
}
