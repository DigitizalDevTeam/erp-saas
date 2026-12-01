using ErpPos.Accounting.Domain;
using ErpPos.Accounting.Infrastructure;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Infrastructure;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Domain;
using ErpPos.Treasury.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Tests;

/// <summary>Sales documents (PHASE-03 part 3): quotation → invoice → partial receipt → credit note, delivery notes, with AR, VAT and stock in the books.</summary>
public sealed class SalesDocTests : IDisposable
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private readonly ErpPosDbContext _db;
    private readonly SalesDocService _docs;
    private readonly CustomerService _customers;
    private readonly StockDocumentService _stockDocs;
    private readonly AccountingService _acc;
    private readonly Warehouse _store;
    private readonly Unit _un;
    private readonly MoneyAccount _bank;
    private readonly Guid _vat = Guid.NewGuid();

    public SalesDocTests()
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
        _store = new Warehouse("B01-A", "Store", Guid.NewGuid(), WarehouseKind.Store);
        _bank = new MoneyAccount("BCI", "BCI", MoneyAccountKind.Bank);
        _db.AddRange(_un, _store, _bank);
        _db.SaveChanges();
        var numbering = new FakeNumbering();
        var stock = new StockService(_db, clock, actor);
        var gateway = new StockGateway(_db, stock, new ConsumptionResolver(_db, new UnitConverter(_db)));
        _stockDocs = new StockDocumentService(_db, stock, new UnitConverter(_db), numbering, actor);
        _customers = new CustomerService(_db, numbering, clock);
        _docs = new SalesDocService(_db, gateway, new CashDesk(_db, numbering, clock, actor), numbering, new Vat16(_vat), _customers, clock, actor);
    }

    public void Dispose() => _db.Dispose();

    private decimal Bal(string code)
    {
        var id = _db.Set<LedgerAccount>().AsNoTracking().Single(a => a.Code == code).Id;
        return _db.Set<JournalLine>().AsNoTracking().Where(l => l.AccountId == id).AsEnumerable().Sum(l => l.Debit - l.Credit);
    }

    private decimal OnHand(Product p) => _db.Set<StockBalance>().AsNoTracking().Where(b => b.ProductId == p.Id).Sum(b => b.QtyOnHand);

    private async Task<Product> Stocked(string name, decimal price, decimal qty, decimal cost)
    {
        var p = new Product(ProductKind.StockItem, name.ToUpperInvariant(), name, _un.Id) { SalePrice = price, PriceIncludesTax = false, TrackStock = true };
        _db.AddRange(p, new ProductTax(p.Id, _vat));
        await _db.SaveChangesAsync();
        Assert.True((await _stockDocs.CreateReceiptAsync(new CreateReceiptRequest(_store.Id, Today, 1, null, [new StockDocLine(p.Id, qty, _un.Id, cost, null, null, null)]))).Success);
        return p;
    }

    private async Task<Guid> Customer(decimal limit = 0) =>
        (await _customers.SaveAsync(null, new SaveCustomerRequest(null, "Hotel Polana", "400555666", null, null, null, limit, 30, null, true, null))).Id!.Value;

    private async Task<Guid> Issue(SalesDocResult draft)
    {
        Assert.True(draft.Success, draft.ErrorMessage);
        var issued = await _docs.IssueAsync(draft.Id!.Value);
        Assert.True(issued.Success, issued.ErrorMessage);
        return draft.Id!.Value;
    }

    private async Task<SalesDocDto> Doc(Guid id) => (await _docs.GetAsync(id))!;

    [Fact]
    public async Task ABillingContractInvoicesThreeMonthsThenEnds()
    {
        var customer = await Customer();
        var billing = new BillingService(_db, _docs, new FakeNumbering(), new SystemClock());
        // Monthly maintenance: 1 160 a month incl. 16 % VAT, January to March.
        var saved = await billing.SaveAsync(null, new SaveBillingContractRequest(customer, "Manutenção do POS", new DateOnly(2026, 1, 1), 1, new DateOnly(2026, 3, 31), 15, true,
            null, [new BillingLineRequest(null, "Manutenção mensal", 1, 1160, _vat)]));
        Assert.True(saved.Success, saved.ErrorMessage);
        var id = saved.Id!.Value;

        // The Hub was off for a while: one run on 20 March catches up January, February and March.
        var run = await billing.RunDueAsync(new DateOnly(2026, 3, 20));
        Assert.Equal((3, 0), (run.Invoices, run.Errors.Count));
        var contract = (await billing.GetAsync(id))!;
        Assert.Equal(3, contract.Invoices.Count);
        Assert.All(contract.Invoices, i => Assert.Equal(1160m, i.Total));
        Assert.Equal([new DateOnly(2026, 3, 1), new DateOnly(2026, 2, 1), new DateOnly(2026, 1, 1)], contract.Invoices.Select(i => i.PeriodStart));
        Assert.Equal((2, new DateOnly(2026, 4, 1)), (contract.Status, contract.NextDate)); // ended after its last period
        Assert.Equal(0, (await billing.RunDueAsync(new DateOnly(2026, 6, 1))).Invoices);

        // The invoices are ordinary issued invoices: the customer owes 3 480, sales 3 000, VAT 480.
        Assert.Equal((3480m, -3000m, -480m), (Bal("411"), Bal("721") + Bal("711"), Bal("4433")));
        var first = await _docs.GetAsync(contract.Invoices[^1].DocumentId);
        Assert.Equal((3, 1, new DateOnly(2026, 1, 16)), (first!.Summary.Type, first.Summary.Status, first.Summary.DueDate));

        // Renewed for three more months (a later end date wakes it up).
        Assert.True((await billing.SaveAsync(id, new SaveBillingContractRequest(customer, "Manutenção do POS", new DateOnly(2026, 1, 1), 1, new DateOnly(2026, 6, 30), 15, true,
            null, [new BillingLineRequest(null, "Manutenção mensal", 1, 1160, _vat)]))).Success);
        Assert.Equal(1, (await billing.RunDueAsync(new DateOnly(2026, 4, 2))).Invoices);
        Assert.Equal((0, 2), ((await billing.GetAsync(id))!.Status, (await billing.GetAsync(id))!.Revision));
        Assert.True((await _acc.TrialBalanceAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), null, "en")).Balanced);
    }

    [Fact]
    public async Task QuotationToInvoiceToReceiptToCreditNoteKeepsArVatAndStock()
    {
        var cola = await Stocked("Cola", 100, 10, 40);
        var customer = await Customer();

        // Quotation: no stock, no books.
        var quote = await Issue(await _docs.SaveDraftAsync(null, new SaveSalesDocumentRequest(0, customer, Today, Today.AddDays(15), null, "PO-77", null, false,
            [new SalesLineRequest(cola.Id, null, null, 4, null, null)])));
        Assert.Equal((10m, 0m), (OnHand(cola), Bal("411")));

        // Invoice from the quotation, goods go now: 4 × 100 + 16 % VAT; cost 4 × 40.
        var invDraft = await _docs.ConvertAsync(quote, new ConvertSalesRequest(3));
        Assert.True((await Doc(invDraft.Id!.Value)).MovesStock is false); // the quotation had no warehouse
        var inv0 = await Doc(invDraft.Id!.Value);
        Assert.True((await _docs.SaveDraftAsync(inv0.Summary.Id, new SaveSalesDocumentRequest(3, customer, Today, null, _store.Id, "PO-77", null, true,
            [new SalesLineRequest(cola.Id, null, null, 4, null, null, SourceLineId: inv0.Lines[0].SourceLineId)], quote))).Success);
        var invoice = await Issue(new SalesDocResult(true, null, null, inv0.Summary.Id));
        Assert.Equal((6m, 464m, -400m, -64m, 160m), (OnHand(cola), Bal("411"), Bal("711"), Bal("4433"), Bal("611")));
        Assert.Equal(2, (await Doc(quote)).Summary.Status); // quotation closed when invoiced
        var receivable = await _db.Set<JournalLine>().AsNoTracking().SingleAsync(l => l.PartyType == PartyType.Customer);
        Assert.Equal((customer, 464m), (receivable.PartyId!.Value, receivable.Debit));

        // Customer pays 300; 164 still open.
        Assert.True((await _docs.ReceiveAsync(new CreateCustomerReceiptRequest(customer, _bank.Id, null, 300, "TRF 9", null))).Success);
        Assert.Equal((300m, 164m), (Bal("121"), Bal("411")));
        Assert.Equal((300m, 164m, 1), ((await Doc(invoice)).Summary.Paid, (await Doc(invoice)).Summary.Outstanding, (await Doc(invoice)).Summary.Status));
        Assert.Equal("sales.paid", (await _docs.VoidAsync(invoice, new VoidSalesRequest("x"))).ErrorCode);

        // Credit note for 1 returned: stock back at its cost, revenue / VAT / receivable down; the invoice is then fully settled.
        var cnDraft = await _docs.ConvertAsync(invoice, new ConvertSalesRequest(5));
        var cn0 = await Doc(cnDraft.Id!.Value);
        Assert.True(cn0.MovesStock);
        Assert.True((await _docs.SaveDraftAsync(cn0.Summary.Id, new SaveSalesDocumentRequest(5, customer, Today, null, _store.Id, null, "Broken", true,
            [new SalesLineRequest(cola.Id, null, null, 1, null, null, SourceLineId: cn0.Lines[0].SourceLineId)], invoice))).Success);
        await Issue(new SalesDocResult(true, null, null, cn0.Summary.Id));
        Assert.Equal((7m, 48m, -300m, -48m, 120m), (OnHand(cola), Bal("411"), Bal("711"), Bal("4433"), Bal("611")));
        Assert.Equal(48m, (await Doc(invoice)).Summary.Outstanding);
        Assert.True((await _docs.ReceiveAsync(new CreateCustomerReceiptRequest(customer, _bank.Id, null, 48, null, null))).Success);
        Assert.Equal((0m, 2), ((await Doc(invoice)).Summary.Outstanding, (await Doc(invoice)).Summary.Status));

        var statement = (await _docs.StatementAsync(customer))!;
        Assert.Equal((0m, 4), (statement.Balance, statement.Rows.Count));
        Assert.True((await _acc.TrialBalanceAsync(Today.AddDays(-1), Today, null, "en")).Balanced);
        var prints = new SalesDocPrints(_db, new PlainBranding(), _docs);
        Assert.True((await prints.PrintAsync(invoice))!.Pdf.Length > 1000);
        Assert.True((await prints.StatementAsync(customer))!.Pdf.Length > 1000);
    }

    [Fact]
    public async Task ADeliveryNoteTakesTheStockAndItsInvoiceDoesNotTakeItAgain()
    {
        var cola = await Stocked("Cola", 100, 10, 40);
        var customer = await Customer();
        var dn = await Issue(await _docs.SaveDraftAsync(null, new SaveSalesDocumentRequest(4, customer, Today, null, _store.Id, null, null, false,
            [new SalesLineRequest(cola.Id, null, null, 5, null, null)])));
        Assert.Equal((5m, 200m, 0m), (OnHand(cola), Bal("611"), Bal("411")));

        var inv = await _docs.ConvertAsync(dn, new ConvertSalesRequest(3));
        Assert.False((await Doc(inv.Id!.Value)).MovesStock);
        await Issue(new SalesDocResult(true, null, null, inv.Id));
        Assert.Equal((5m, 200m, 580m), (OnHand(cola), Bal("611"), Bal("411")));
        Assert.Equal(2, (await Doc(dn)).Summary.Status); // fully invoiced
        Assert.Equal("sales.nothing_open", (await _docs.ConvertAsync(dn, new ConvertSalesRequest(3))).ErrorCode);
    }

    [Fact]
    public async Task TheCreditLimitStopsAnInvoiceAndVoidingAnInvoiceBringsTheGoodsBack()
    {
        var cola = await Stocked("Cola", 100, 10, 40);
        var customer = await Customer(limit: 300);
        var tooMuch = await _docs.SaveDraftAsync(null, new SaveSalesDocumentRequest(3, customer, Today, null, _store.Id, null, null, true,
            [new SalesLineRequest(cola.Id, null, null, 3, null, null)]));
        Assert.Equal("sales.credit_limit", (await _docs.IssueAsync(tooMuch.Id!.Value)).ErrorCode);

        Assert.True((await _docs.SaveDraftAsync(tooMuch.Id!.Value, new SaveSalesDocumentRequest(3, customer, Today, null, _store.Id, null, null, true,
            [new SalesLineRequest(cola.Id, null, null, 2, null, null)]))).Success);
        var invoice = await Issue(new SalesDocResult(true, null, null, tooMuch.Id));
        Assert.Equal((8m, 232m), (OnHand(cola), Bal("411")));
        Assert.True((await _docs.VoidAsync(invoice, new VoidSalesRequest("Wrong customer"))).Success);
        Assert.Equal((10m, 0m, 0m, 0m), (OnHand(cola), Bal("411"), Bal("711"), Bal("611")));
        Assert.True((await _acc.TrialBalanceAsync(Today.AddDays(-1), Today, null, "en")).Balanced);
    }

    [Fact]
    public async Task Phase3ExitQuotationProformaInvoicePartialPaymentCreditNote()
    {
        // PHASE-03 exit test (sales side): quotation → proforma → invoice → partial payment → credit note, with correct AR, VAT and stock.
        var cola = await Stocked("Cola", 100, 20, 40);
        var customer = await Customer();
        var quote = await Issue(await _docs.SaveDraftAsync(null, new SaveSalesDocumentRequest(0, customer, Today, null, null, null, null, false,
            [new SalesLineRequest(cola.Id, null, null, 10, null, null)])));
        var proforma = await _docs.ConvertAsync(quote, new ConvertSalesRequest(1));
        await Issue(proforma);
        var invDraft = await _docs.ConvertAsync(proforma.Id!.Value, new ConvertSalesRequest(3));
        var inv0 = await Doc(invDraft.Id!.Value);
        Assert.True((await _docs.SaveDraftAsync(inv0.Summary.Id, new SaveSalesDocumentRequest(3, customer, Today, null, _store.Id, null, null, true,
            [new SalesLineRequest(cola.Id, null, null, 10, null, null, SourceLineId: inv0.Lines[0].SourceLineId)], proforma.Id))).Success);
        var invoice = await Issue(new SalesDocResult(true, null, null, inv0.Summary.Id));
        Assert.Equal((10m, 1160m, -1000m, -160m), (OnHand(cola), Bal("411"), Bal("711"), Bal("4433")));

        Assert.True((await _docs.ReceiveAsync(new CreateCustomerReceiptRequest(customer, _bank.Id, null, 500, null, null))).Success);
        var cn = await _docs.ConvertAsync(invoice, new ConvertSalesRequest(5));
        var cn0 = await Doc(cn.Id!.Value);
        Assert.True((await _docs.SaveDraftAsync(cn0.Summary.Id, new SaveSalesDocumentRequest(5, customer, Today, null, _store.Id, null, null, true,
            [new SalesLineRequest(cola.Id, null, null, 2, null, null, SourceLineId: cn0.Lines[0].SourceLineId)], invoice))).Success);
        await Issue(new SalesDocResult(true, null, null, cn0.Summary.Id));

        Assert.Equal((12m, 428m, -800m, -128m, 320m), (OnHand(cola), Bal("411"), Bal("711"), Bal("4433"), Bal("611")));
        Assert.Equal(428m, (await Doc(invoice)).Summary.Outstanding);
        var vat = new VatService(_db, new PlainBranding());
        Assert.Equal(128m, (await vat.ModeloAAsync(new Accounting.Contracts.VatReturnRequest(Today.Year, Today.Month, true))).Fields["02"]);
        Assert.True((await _acc.TrialBalanceAsync(Today.AddDays(-1), Today, null, "en")).Balanced);

        // Targets: actual net sales of the month = 1000 − 200.
        var targets = new SalesTargetService(_db);
        Assert.True((await targets.SaveAsync(new SaveSalesTargetRequest(null, Today.Year, Today.Month, 1600))).Success);
        var row = (await targets.YearAsync(Today.Year)).Single(r => r.BranchId is null && r.Month == Today.Month);
        Assert.Equal((1600m, 800m, 50m), (row.Target, row.Actual, row.Percent));
    }

    private sealed class PlainBranding : ErpPos.Platform.Documents.IDocumentBrandingSource
    {
        public Task<ErpPos.Platform.Documents.DocumentBranding> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ErpPos.Platform.Documents.DocumentBranding("Loja", null, null, null, null, null, "#1F6FB2", null, null, "pt", "MZN"));
    }
}
