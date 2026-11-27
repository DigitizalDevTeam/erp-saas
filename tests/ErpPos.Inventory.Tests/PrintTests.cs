using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Tests;

/// <summary>Inventory prints and the Code 128 barcode (PRODUCTS-INVENTORY "Prints").</summary>
public sealed class PrintTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 11, 27);
    private readonly ErpPosDbContext _db;
    private readonly StockDocumentService _docs;
    private readonly TransferService _transfers;
    private readonly CountService _counts;
    private readonly InventoryPrints _prints;
    private readonly Warehouse _store;
    private readonly Warehouse _kitchen;
    private readonly Unit _un;

    public PrintTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new InventoryModel()]);
        _un = new Unit("Unit", "un", UnitKind.Count, 0);
        _store = new Warehouse("B01-A", "Store", Guid.NewGuid(), WarehouseKind.Store);
        _kitchen = new Warehouse("B01-K", "Kitchen", _store.BranchId, WarehouseKind.Kitchen);
        _db.AddRange(_un, _store, _kitchen, new Warehouse("TRANSIT", "In transit", null, WarehouseKind.Transit));
        _db.SaveChanges();
        var numbering = new FakeNumbering();
        var stock = new StockService(_db, new SystemClock(), new SystemActor());
        _docs = new StockDocumentService(_db, stock, new UnitConverter(_db), numbering, new SystemActor());
        _transfers = new TransferService(_db, stock, new UnitConverter(_db), numbering, new SystemActor(), new SystemClock());
        _counts = new CountService(_db, stock, numbering, new SystemActor(), new SystemClock());
        _prints = new InventoryPrints(_db, _docs, _transfers, _counts, new FakeBranding(), new SystemClock());
    }

    public void Dispose() => _db.Dispose();

    private Product NewProduct(string name)
    {
        var p = new Product(ProductKind.StockItem, name.ToUpperInvariant().Replace(' ', '-'), name, _un.Id) { SalePrice = 50 };
        _db.Add(p);
        _db.SaveChanges();
        return p;
    }

    private async Task<Guid> Receive(Product p, decimal qty)
    {
        var r = await _docs.CreateReceiptAsync(new CreateReceiptRequest(_store.Id, Today, 1, "Fornecedor X", [new StockDocLine(p.Id, qty, _un.Id, 30, null, null, null)]));
        Assert.True(r.Success, r.ErrorMessage);
        return r.Id!.Value;
    }

    private static void AssertPdf(RenderedDocument? doc, int pages = 1)
    {
        Assert.NotNull(doc);
        Assert.True(doc.Pdf.Length > 1000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(doc.Pdf, 0, 4));
        Assert.Equal(pages, doc.Pages.Count);
    }

    [Fact]
    public void Code128TableIsValid()
    {
        Assert.Equal(107, Code128.Patterns.Count);
        Assert.Equal(107, Code128.Patterns.Distinct().Count());
        for (var i = 0; i < 106; i++)
        {
            var p = Code128.Patterns[i];
            Assert.Equal(6, p.Length);
            Assert.Equal(11, p.Sum(c => c - '0'));

            // Bars (1st, 3rd, 5th) always add up to an even number of modules: a typo breaks this.
            Assert.Equal(0, ((p[0] - '0') + (p[2] - '0') + (p[4] - '0')) % 2);
        }

        Assert.Equal(13, Code128.Patterns[106].Sum(c => c - '0'));
    }

    [Fact]
    public void Code128UsesDigitPairsForNumbersAndAddsTheChecksum()
    {
        var ean = Code128.Encode("5449000000996");  // odd length: code set B
        Assert.Equal(104, ean[0]);

        var even = Code128.Encode("12345678");
        Assert.Equal([105, 12, 34, 56, 78], even.Take(5));
        Assert.Equal((105 + (1 * 12) + (2 * 34) + (3 * 56) + (4 * 78)) % 103, even[5]);
        Assert.Equal(106, even[^1]);

        var text = Code128.Encode("P00001");
        Assert.Equal(['P' - 32, '0' - 32], text.Skip(1).Take(2));
        Assert.False(Code128.CanEncode("Açúcar"));
        Assert.StartsWith("<svg", Code128.Svg("P00001"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("pt-PT,pt;q=0.9", "pt")]
    [InlineData("EN-gb", "en")]
    [InlineData("fr", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void DocumentsUseTheLanguageSelectedOnThePc(string? header, string? expected)
    {
        var language = new DocumentLanguage();
        language.SetFromHeader(header);
        Assert.Equal(expected, language.Requested);
    }

    [Fact]
    public async Task StockListPrintsTheWarehousesAsked()
    {
        await Receive(NewProduct("Coca Cola"), 12);

        AssertPdf(await _prints.StockListAsync([_store.Id], singleWarehouse: true, null));
        AssertPdf(await _prints.StockListAsync([_store.Id, _kitchen.Id], singleWarehouse: false, "coca"));
    }

    [Fact]
    public async Task DocumentsOutsideTheUsersWarehousesAreNotPrinted()
    {
        var receipt = await Receive(NewProduct("Coca Cola"), 12);

        AssertPdf(await _prints.ReceiptAsync(receipt, [_store.Id]));
        Assert.Null(await _prints.ReceiptAsync(receipt, [_kitchen.Id]));
        Assert.Null(await _prints.ReceiptAsync(Guid.NewGuid(), [_store.Id]));
    }

    [Fact]
    public async Task AdjustmentTransferAndCountSheetsPrint()
    {
        var p = NewProduct("Coca Cola");
        await Receive(p, 12);
        var adj = await _docs.CreateAdjustmentAsync(new CreateAdjustmentRequest(_store.Id, Today, 0, "Partido", "Joao", [new StockDocLine(p.Id, 1, _un.Id, null, null, null, null)]), null);
        Assert.True(adj.Success, adj.ErrorMessage);
        var tr = await _transfers.CreateAsync(new CreateTransferRequest(_store.Id, _kitchen.Id, Today, null, [new StockDocLine(p.Id, 2, _un.Id, null, null, null, null)], SendNow: true, ReceiveNow: false));
        Assert.True(tr.Success, tr.ErrorMessage);
        var count = await _counts.StartAsync(new StartCountRequest(_store.Id, Today, null, null));
        Assert.True(count.Success, count.ErrorMessage);

        AssertPdf(await _prints.AdjustmentAsync(adj.Id!.Value, [_store.Id]));
        AssertPdf(await _prints.TransferAsync(tr.Id!.Value, [_kitchen.Id])); // the receiving side may print it too
        AssertPdf(await _prints.CountAsync(count.Id!.Value, blind: true, [_store.Id]));
        AssertPdf(await _prints.CountAsync(count.Id!.Value, blind: false, [_store.Id]));
        Assert.Null(await _prints.CountAsync(count.Id!.Value, blind: true, [_kitchen.Id]));
    }

    [Fact]
    public async Task LabelsPrintOnePagePerCopyAndRefuseHugeRuns()
    {
        var p = NewProduct("Coca Cola");
        _db.Add(new Barcode(p.Id, "5449000000996", _un.Id, 1));
        await _db.SaveChangesAsync();

        AssertPdf(await _prints.LabelsAsync([new LabelLine(p.Id, null, 3)]), pages: 3);
        Assert.Null(await _prints.LabelsAsync([new LabelLine(p.Id, null, InventoryPrints.MaxLabels + 1)]));
        Assert.Null(await _prints.LabelsAsync([new LabelLine(Guid.NewGuid(), null, 1)]));
    }

    private sealed class FakeBranding : IDocumentBrandingSource
    {
        public Task<DocumentBranding> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DocumentBranding("Loja Teste", "400000000", "Av. 25 de Setembro", null, null, null, "#1F6FB2", null, null, "pt", "MZN"));
    }

    private sealed class FakeNumbering : IDocumentNumbering
    {
        private int _next;

        public Task<string> NextAsync(string documentType, DateOnly businessDate, Guid? tillId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult($"NO-{++_next}");
    }
}
