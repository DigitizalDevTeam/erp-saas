using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Domain;
using ErpPos.Accounting.Infrastructure;
using ErpPos.Inventory.Domain;
using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Purchases.Contracts;
using ErpPos.Purchases.Domain;
using ErpPos.Purchases.Infrastructure;
using ErpPos.Sales.Infrastructure;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Contracts;
using ErpPos.Treasury.Domain;
using ErpPos.Treasury.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Tests;

/// <summary>Purchases core (PHASE-03 part 1): order → goods received → bill → payment, with GRNI, payable and VAT input in the books.</summary>
public sealed class PurchaseTests : IDisposable
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private readonly ErpPosDbContext _db;
    private readonly PurchaseService _purchases;
    private readonly AccountingService _acc;
    private readonly Warehouse _store;
    private readonly Unit _un;
    private readonly MoneyAccount _bank;
    private readonly Guid _vat = Guid.NewGuid();

    public PurchaseTests()
    {
        var clock = new SystemClock();
        var actor = new TillActor(Guid.NewGuid());
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new SaveHookInterceptor([new PostingHook(clock, actor)]), new AuditInterceptor(clock, actor))
            .Options;
        _db = new ErpPosDbContext(options, [new InventoryModel(), new SalesModel(), new TreasuryModel(), new AccountingModel(), new PurchasesModel()]);
        _acc = new AccountingService(_db, clock, actor);
        _acc.EnsureDefaultsAsync().GetAwaiter().GetResult();
        _un = new Unit("Unit", "un", UnitKind.Count, 0);
        _store = new Warehouse("B01-A", "Store", Guid.NewGuid(), WarehouseKind.Store);
        _bank = new MoneyAccount("BCI", "BCI", MoneyAccountKind.Bank);
        _db.AddRange(_un, _store, _bank);
        _db.SaveChanges();
        var stock = new StockService(_db, clock, actor);
        var gateway = new StockGateway(_db, stock, new ConsumptionResolver(_db, new UnitConverter(_db)));
        _purchases = new PurchaseService(_db, gateway, new CashDesk(_db, new FakeNumbering(), clock, actor), new FakeNumbering(), new Vat16(_vat), clock, actor);
    }

    public void Dispose() => _db.Dispose();

    private decimal Bal(string code)
    {
        var id = _db.Set<LedgerAccount>().AsNoTracking().Single(a => a.Code == code).Id;
        return _db.Set<JournalLine>().AsNoTracking().Where(l => l.AccountId == id).AsEnumerable().Sum(l => l.Debit - l.Credit);
    }

    private decimal OnHand(Product p) => _db.Set<StockBalance>().AsNoTracking().Where(b => b.ProductId == p.Id).Sum(b => b.QtyOnHand);

    private async Task<Guid> Vendor() => (await _purchases.SaveVendorAsync(null, new SaveVendorRequest(null, "Distribuidora Sol", "400777888", null, null, null, 30, true, null))).Id!.Value;

    private async Task<Guid> Issued(PurchaseResult draft)
    {
        Assert.True(draft.Success, draft.ErrorMessage);
        var issued = await _purchases.IssueAsync(draft.Id!.Value);
        Assert.True(issued.Success, issued.ErrorMessage);
        return draft.Id!.Value;
    }

    private async Task<PurchaseDocDto> Doc(Guid id) => (await _purchases.GetAsync(id))!;

    [Fact]
    public async Task PaymentRequestsAreApprovedByAnotherPersonAndPaidInABatchAndAnAdvanceIsSettled()
    {
        var clock = new SystemClock();
        var asker = new PaymentsService(_db, new FakeNumbering(), clock, new TillActor(Guid.NewGuid()));
        var manager = new PaymentsService(_db, new FakeNumbering(), clock, new TillActor(Guid.NewGuid()));
        var today = DateOnly.FromDateTime(DateTime.Now);
        NoNames names = (_, _) => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());

        var rent = (await asker.SaveRequestAsync(null, new SavePaymentRequestRequest(today, today.AddDays(3), "Imobiliária Sol", "Renda", 5000, "Renda de Dezembro", null))).Id!.Value;
        var water = (await asker.SaveRequestAsync(null, new SavePaymentRequestRequest(today, null, "FIPAG", "Água", 1160, null, null))).Id!.Value;
        Assert.True((await asker.SubmitAsync(rent)).Success);
        Assert.True((await asker.SubmitAsync(water)).Success);
        Assert.Equal("request.state", (await asker.DecideAsync(rent, new DecisionRequest(true, null))).ErrorCode); // not your own
        Assert.True((await manager.DecideAsync(rent, new DecisionRequest(true, null))).Success);
        Assert.True((await manager.DecideAsync(water, new DecisionRequest(true, "ok"))).Success);
        var odd = (await asker.SaveRequestAsync(null, new SavePaymentRequestRequest(today, null, "Fulano", null, 99, null, null))).Id!.Value;
        await asker.SubmitAsync(odd);
        Assert.Equal("request.state", (await manager.DecideAsync(odd, new DecisionRequest(false, null))).ErrorCode); // say why
        Assert.True((await manager.DecideAsync(odd, new DecisionRequest(false, "Sem factura"))).Success);

        // Both approved requests in one batch: approved, then paid from the bank in one go.
        var batch = await manager.CreateBatchAsync(new CreateBatchRequest(today, _bank.Id, [rent, water], "Pagamentos da semana"));
        Assert.True(batch.Success, batch.ErrorMessage);
        Assert.Equal("batch.requests", (await manager.CreateBatchAsync(new CreateBatchRequest(today, _bank.Id, [rent], null))).ErrorCode); // already in a batch
        Assert.Equal("batch.state", (await manager.PayBatchAsync(batch.Id!.Value)).ErrorCode); // approve first
        Assert.True((await manager.ApproveBatchAsync(batch.Id!.Value)).Success);
        Assert.True((await manager.PayBatchAsync(batch.Id!.Value)).Success);
        Assert.Equal((-6160m, 6160m), (Bal("121"), Bal("688")));
        var requests = await manager.RequestsAsync(null, (i, c) => names(i, c));
        Assert.All(requests.Where(r => r.Id != odd), r => Assert.Equal(4, r.Status));
        Assert.Equal(6160m, Assert.Single(await manager.BatchesAsync((i, c) => names(i, c))).Total);

        // An advance of 2 000 to a cook: 1 500 spent on the market, 500 back to the bank.
        var advance = await manager.CreateAdvanceAsync(new CreateAdvanceRequest(today, "João Cozinheiro", null, 2000, _bank.Id, "Compras no mercado"));
        Assert.True(advance.Success, advance.ErrorMessage);
        Assert.Equal(2000m, Bal("452"));
        Assert.Equal("advance.amounts", (await manager.SettleAsync(advance.Id!.Value, new SettleAdvanceRequest(today, 1800, 500, _bank.Id, null))).ErrorCode);
        Assert.True((await manager.SettleAsync(advance.Id!.Value, new SettleAdvanceRequest(today, 1500, 500, _bank.Id, "Facturas do mercado"))).Success);
        Assert.Equal((0m, 7660m, -7660m), (Bal("452"), Bal("688"), Bal("121")));
        Assert.Equal(1, Assert.Single(await manager.AdvancesAsync(false)).Status);

        // The forecast sees the money now and a request still waiting to be paid.
        var pending = (await asker.SaveRequestAsync(null, new SavePaymentRequestRequest(today, today.AddDays(8), "EDM", "Energia", 300, null, null))).Id!.Value;
        await asker.SubmitAsync(pending);
        var forecast = await new CashForecastService(_db, clock).ForecastAsync(4);
        Assert.Equal(-7660m, forecast.MoneyNow);
        Assert.Equal(300m, forecast.Weeks.Sum(w => w.Out));
        Assert.All(forecast.Weeks, w => Assert.True(w.Alert)); // below zero all along
        Assert.True((await _acc.TrialBalanceAsync(today.AddDays(-1), today.AddDays(1), null, "en")).Balanced);
    }

    private delegate Task<IReadOnlyDictionary<Guid, string>> NoNames(IReadOnlyCollection<Guid> ids, CancellationToken ct);

    [Fact]
    public async Task APaymentCarriesItsCostCentreToTheExpenseAndPrintsAVoucher()
    {
        var clock = new SystemClock();
        var centre = (await new CostCentreService(_db, clock, new TillActor(Guid.NewGuid())).SaveCentreAsync(null,
            new SaveCostCentreRequest("COZ", "Cozinha", null, null, null, true))).Id!.Value;
        var asker = new PaymentsService(_db, new FakeNumbering(), clock, new TillActor(Guid.NewGuid()));
        var manager = new PaymentsService(_db, new FakeNumbering(), clock, new TillActor(Guid.NewGuid()));
        var today = DateOnly.FromDateTime(DateTime.Now);
        var id = (await asker.SaveRequestAsync(null, new SavePaymentRequestRequest(today, null, "Gás Moz", "Gás", 2500, null, null, centre))).Id!.Value;
        await asker.SubmitAsync(id);
        await manager.DecideAsync(id, new DecisionRequest(true, null));
        Assert.True((await manager.PayRequestAsync(id, new PayRequestRequest(_bank.Id, today))).Success);

        var expense = _db.Set<LedgerAccount>().Single(a => a.Code == "688").Id;
        Assert.Equal(2500m, _db.Set<JournalLine>().AsNoTracking().Where(l => l.AccountId == expense && l.CostCentreId == centre).AsEnumerable().Sum(l => l.Debit - l.Credit));
        var request = (await manager.RequestsAsync(null, (_, _) => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>()))).Single();
        Assert.Equal(centre, request.CostCentreId);
        var voucher = await new TreasuryPrints(_db, new FakeBranding()).VoucherAsync(request.MovementId!.Value);
        Assert.True(voucher!.Pdf.Length > 1000);
    }

    [Fact]
    public async Task OrderReceiveBillPayKeepsStockGrniPayableAndVatRight()
    {
        var cola = new Product(ProductKind.StockItem, "COLA", "Coca Cola", _un.Id) { TrackStock = true };
        _db.AddRange(cola, new ProductTax(cola.Id, _vat));
        await _db.SaveChangesAsync();
        var vendor = await Vendor();

        var order = await Issued(await _purchases.SaveDraftAsync(null, new SavePurchaseDocumentRequest(2, vendor, Today, null, null, null, null,
            [new PurchaseLineRequest(cola.Id, null, null, 10, _un.Id, 50)])));
        Assert.Equal((500m, 80m, 580m), ((await Doc(order)).NetTotal, (await Doc(order)).TaxTotal, (await Doc(order)).Summary.Total));
        Assert.Equal(0m, OnHand(cola)); // an order takes nothing in

        // Goods received for 6 of 10, with a lot: stock in at cost, against goods received not invoiced.
        var grDraft = await _purchases.ConvertAsync(order, new ConvertDocumentRequest(3));
        var gr0 = await Doc(grDraft.Id!.Value);
        Assert.True((await _purchases.SaveDraftAsync(gr0.Summary.Id, new SavePurchaseDocumentRequest(3, vendor, Today, null, _store.Id, null, null,
            [new PurchaseLineRequest(cola.Id, null, null, 6, _un.Id, 50, LotNo: "L-1", SourceLineId: gr0.Lines[0].SourceLineId)]))).Success);
        var gr = await Issued(new PurchaseResult(true, null, null, gr0.Summary.Id));
        Assert.Equal((6m, 300m, -300m), (OnHand(cola), Bal("261"), Bal("428")));
        Assert.Equal(1, (await Doc(order)).Summary.Status); // 4 still to receive
        Assert.Equal(4m, (await Doc(order)).Lines[0].OpenQty);

        // Over-receiving the rest is refused; the remaining 4 close the order.
        var rest = await _purchases.ConvertAsync(order, new ConvertDocumentRequest(3));
        var rest0 = await Doc(rest.Id!.Value);
        Assert.Equal(4m, rest0.Lines[0].Qty);
        Assert.True((await _purchases.SaveDraftAsync(rest0.Summary.Id, new SavePurchaseDocumentRequest(3, vendor, Today, null, _store.Id, null, null,
            [new PurchaseLineRequest(cola.Id, null, null, 5, _un.Id, 50, SourceLineId: rest0.Lines[0].SourceLineId)]))).Success);
        Assert.Equal("purchase.over", (await _purchases.IssueAsync(rest0.Summary.Id)).ErrorCode);
        Assert.True((await _purchases.VoidAsync(rest0.Summary.Id, new VoidPurchaseRequest(""))).Success); // a draft is just deleted

        // Bill for the 6 received, at 52 instead of 50: the 12 difference is a price variance.
        var billDraft = await _purchases.ConvertAsync(gr, new ConvertDocumentRequest(4));
        var b0 = await Doc(billDraft.Id!.Value);
        Assert.True((await _purchases.SaveDraftAsync(b0.Summary.Id, new SavePurchaseDocumentRequest(4, vendor, Today, null, null, "FT 2026/123", null,
            [new PurchaseLineRequest(cola.Id, null, null, 6, _un.Id, 52, SourceLineId: b0.Lines[0].SourceLineId)]))).Success);
        var bill = await Issued(new PurchaseResult(true, null, null, b0.Summary.Id));
        var billDoc = await Doc(bill);
        Assert.Equal((312m, 49.92m, 361.92m), (billDoc.NetTotal, billDoc.TaxTotal, billDoc.Summary.Total));
        Assert.Equal((0m, 12m, 49.92m, -361.92m), (Bal("428"), Bal("611"), Bal("4432"), Bal("421")));
        Assert.Equal(2, (await Doc(gr)).Summary.Status); // fully billed
        Assert.NotNull(billDoc.Summary.DueDate);
        var payable = await _db.Set<JournalLine>().AsNoTracking().SingleAsync(l => l.PartyType == PartyType.Vendor);
        Assert.Equal(vendor, payable.PartyId);

        // Pay 200 now, the rest later: the bill closes when paid.
        Assert.True((await _purchases.PayAsync(new CreateSupplierPaymentRequest(vendor, _bank.Id, null, 200, "TRF 1", null))).Success);
        Assert.Equal((-200m, -161.92m), (Bal("121"), Bal("421")));
        Assert.Equal((200m, 161.92m, 1), ((await Doc(bill)).Summary.Paid, (await Doc(bill)).Summary.Outstanding, (await Doc(bill)).Summary.Status));
        Assert.Equal("purchase.paid", (await _purchases.VoidAsync(bill, new VoidPurchaseRequest("Wrong"))).ErrorCode);
        var second = await _purchases.PayAsync(new CreateSupplierPaymentRequest(vendor, _bank.Id, null, 161.92m, null, null));
        Assert.Equal((0m, 2), ((await Doc(bill)).Summary.Outstanding, (await Doc(bill)).Summary.Status));
        Assert.Equal(0m, (await _purchases.VendorsAsync(null, false))[0].Balance);

        // Voiding the second payment brings the money back and opens the bill again.
        Assert.True((await _purchases.VoidPaymentAsync(second.Id!.Value)).Success);
        Assert.Equal((-200m, -161.92m, 1), (Bal("121"), Bal("421"), (await Doc(bill)).Summary.Status));

        var tb = await _acc.TrialBalanceAsync(Today.AddDays(-1), Today, null, "en");
        Assert.True(tb.Balanced);

        var prints = new PurchasePrints(_db, new NoBranding());
        foreach (var id in new[] { order, gr, bill })
        {
            Assert.True((await prints.PrintAsync(id))!.Pdf.Length > 1000);
        }
    }

    [Fact]
    public async Task AServiceBillIsAnExpenseAndACreditNoteTakesItBack()
    {
        var vendor = await Vendor();
        var bill = await Issued(await _purchases.SaveDraftAsync(null, new SavePurchaseDocumentRequest(4, vendor, Today, null, null, "EDM 55", null,
            [new PurchaseLineRequest(null, null, "Electricidade Novembro", 1, null, 1000, TaxCodeIds: [_vat])])));
        Assert.Equal((1000m, 160m, -1160m), (Bal("623"), Bal("4432"), Bal("421")));

        var vat = new VatService(_db, new NoBranding());
        Assert.Equal((0m, 160m), await vat.InputVatAsync(Today, Today));
        var a = await vat.ModeloAAsync(new Accounting.Contracts.VatReturnRequest(Today.Year, Today.Month, true));
        Assert.Equal((160m, 160m, 0m, 160m), (a.Fields["07"], a.Fields["12"], a.Fields["14"], a.Fields["15"]));

        // The supplier credits half: the payable, expense and VAT go down by half.
        var credit = await _purchases.ConvertAsync(bill, new ConvertDocumentRequest(5));
        var c0 = await Doc(credit.Id!.Value);
        Assert.True((await _purchases.SaveDraftAsync(c0.Summary.Id, new SavePurchaseDocumentRequest(5, vendor, Today, null, null, "NC 9", null,
            [new PurchaseLineRequest(null, null, "Desconto", 1, null, 500, TaxCodeIds: [_vat])], bill))).Success);
        await Issued(new PurchaseResult(true, null, null, c0.Summary.Id));
        Assert.Equal((500m, 80m, -580m), (Bal("623"), Bal("4432"), Bal("421")));
        Assert.Equal(580m, (await _purchases.VendorsAsync(null, false))[0].Balance);
        Assert.Equal(2, (await Doc(c0.Summary.Id)).Summary.Status);
    }

    [Fact]
    public async Task ExpensesPaidNowOrOwedPostToTheirCategoryAccount()
    {
        var expenses = new ExpenseService(_db, new CashDesk(_db, new FakeNumbering(), new SystemClock(), new TillActor(Guid.NewGuid())), new FakeNumbering(), new Vat16(_vat),
            new SystemClock(), new NoBranding());
        var fuel = (await expenses.SaveCategoryAsync(null, new SaveExpenseCategoryRequest("Combustível", true))).Id!.Value;
        var rent = (await expenses.SaveCategoryAsync(null, new SaveExpenseCategoryRequest("Renda", true))).Id!.Value;
        var accounts = (await _acc.AccountsAsync("pt")).ToDictionary(a => a.Code, a => a.Id);
        Assert.True((await _acc.SaveMappingAsync(new Accounting.Contracts.SaveMappingRequest(Accounting.Contracts.MappingKeys.ExpensesExpense,
            Accounting.Contracts.MappingScopes.ExpenseCategory, rent, accounts["688"]))).Success);

        // Fuel paid now from the bank, with VAT.
        var paid = await expenses.CreateAsync(new CreateExpenseRequest(Today, fuel, "Gasóleo carrinha", 1000, _vat, null, "REC 12", _bank.Id));
        Assert.True(paid.Success, paid.ErrorMessage);
        Assert.Equal((1000m, 160m, -1160m), (Bal("623"), Bal("4432"), Bal("121")));

        // Rent owed to the landlord (on his account), to the overridden account.
        var landlord = await Vendor();
        Assert.Equal("expense.who", (await expenses.CreateAsync(new CreateExpenseRequest(Today, rent, "Renda", 5000, null, null, null, null))).ErrorCode);
        var owed = await expenses.CreateAsync(new CreateExpenseRequest(Today, rent, "Renda Dezembro", 5000, null, landlord, null, null));
        Assert.Equal((5000m, -5000m), (Bal("688"), Bal("421")));
        Assert.Equal(5000m, (await _purchases.VendorsAsync(null, false))[0].Balance);

        // Voiding brings the money back and clears the expense.
        Assert.True((await expenses.VoidAsync(paid.Id!.Value, new VoidPurchaseRequest("Duplicado"))).Success);
        Assert.Equal((0m, 0m, 0m), (Bal("623"), Bal("4432"), Bal("121")));
        Assert.True((await expenses.VoidAsync(owed.Id!.Value, new VoidPurchaseRequest("Errado"))).Success);
        Assert.Equal((0m, 0m), (Bal("688"), Bal("421")));
        Assert.True((await _acc.TrialBalanceAsync(Today.AddDays(-1), Today, null, "en")).Balanced);
        Assert.True((await expenses.PrintAsync(paid.Id!.Value))!.Pdf.Length > 1000);
    }

    private sealed class NoBranding : ErpPos.Platform.Documents.IDocumentBrandingSource
    {
        public Task<ErpPos.Platform.Documents.DocumentBranding> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ErpPos.Platform.Documents.DocumentBranding("Loja", null, null, null, null, null, "#1F6FB2", null, null, "pt", "MZN"));
    }
}
