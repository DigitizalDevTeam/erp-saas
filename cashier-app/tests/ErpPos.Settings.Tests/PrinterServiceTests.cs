using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.Settings.Infrastructure;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Settings.Tests;

public sealed class PrinterServiceTests : IDisposable
{
    private static readonly string OnePage = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47]);

    private readonly ErpPosDbContext _db;
    private readonly FakeDriver _driver = new();
    private readonly PrinterService _printers;

    public PrinterServiceTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new SettingsModel()]);
        _printers = new PrinterService(_db, _driver);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task InstalledPrintersAreListedNotSharedByDefault()
    {
        var list = await _printers.ListServerAsync();

        Assert.Equal(2, list.Count);
        Assert.All(list, p => Assert.False(p.IsShared));
        Assert.Empty(await _printers.ListSharedAsync());
    }

    [Fact]
    public async Task SharingAPrinterShowsItToOtherPcsWithItsLabel()
    {
        var result = await _printers.SaveAsync(new SaveSharedPrinterRequest("HP LaserJet", "  Laser escritório ", true));

        Assert.True(result.Success);
        var shared = Assert.Single(await _printers.ListSharedAsync());
        Assert.Equal("HP LaserJet", shared.PrinterName);
        Assert.Equal("Laser escritório", shared.Label);
    }

    [Fact]
    public async Task CannotShareAPrinterThatIsNotInstalled()
    {
        var result = await _printers.SaveAsync(new SaveSharedPrinterRequest("Ghost", "x", true));

        Assert.Equal("printer.not_found", result.ErrorCode);
    }

    [Fact]
    public async Task PrintingOnlyWorksOnSharedPrinters()
    {
        var notShared = await _printers.PrintAsync(new ServerPrintRequest("HP LaserJet", "Fatura", [OnePage], 300, 1));
        Assert.Equal("printer.not_shared", notShared.ErrorCode);

        await _printers.SaveAsync(new SaveSharedPrinterRequest("HP LaserJet", "", true));
        var ok = await _printers.PrintAsync(new ServerPrintRequest("HP LaserJet", "Fatura", [OnePage], 300, 50));

        Assert.True(ok.Success);
        var job = Assert.Single(_driver.Jobs);
        Assert.Equal(PrinterService.MaxCopies, job.Copies);
        Assert.Single(job.Pages);
    }

    [Fact]
    public async Task UnsharingStopsPrinting()
    {
        await _printers.SaveAsync(new SaveSharedPrinterRequest("HP LaserJet", "", true));
        await _printers.SaveAsync(new SaveSharedPrinterRequest("HP LaserJet", "", false));

        var result = await _printers.PrintAsync(new ServerPrintRequest("HP LaserJet", "Fatura", [OnePage], 300, 1));

        Assert.Equal("printer.not_shared", result.ErrorCode);
        Assert.Empty(_driver.Jobs);
    }

    [Fact]
    public async Task AdminTestPageWorksBeforeSharing()
    {
        var result = await _printers.PrintAsync(new ServerPrintRequest("POS-80", "Teste", [OnePage], 300, 1), allowUnshared: true);

        Assert.True(result.Success);
        Assert.Equal("POS-80", Assert.Single(_driver.Jobs).Printer);
    }

    [Fact]
    public async Task BadPagesAreRejected()
    {
        await _printers.SaveAsync(new SaveSharedPrinterRequest("HP LaserJet", "", true));

        Assert.Equal("printer.pages", (await _printers.PrintAsync(new ServerPrintRequest("HP LaserJet", "x", [], 300, 1))).ErrorCode);
        Assert.Equal("printer.pages", (await _printers.PrintAsync(new ServerPrintRequest("HP LaserJet", "x", ["not base64!"], 300, 1))).ErrorCode);
        Assert.Equal("printer.dpi", (await _printers.PrintAsync(new ServerPrintRequest("HP LaserJet", "x", [OnePage], 5, 1))).ErrorCode);
    }

    [Fact]
    public async Task DriverErrorsAreReported()
    {
        await _printers.SaveAsync(new SaveSharedPrinterRequest("HP LaserJet", "", true));
        _driver.FailWith = "Out of paper";

        var result = await _printers.PrintAsync(new ServerPrintRequest("HP LaserJet", "x", [OnePage], 300, 1));

        Assert.False(result.Success);
        Assert.Equal("Out of paper", result.ErrorMessage);
    }

    private sealed class FakeDriver : IServerPrinterDriver
    {
        public List<(string Printer, IReadOnlyList<byte[]> Pages, int Copies)> Jobs { get; } = [];

        public string? FailWith { get; set; }

        public IReadOnlyList<InstalledPrinter> ListInstalled() =>
            [new("HP LaserJet", true, true), new("POS-80", false, true)];

        public Task<string?> PrintAsync(string printerName, string title, IReadOnlyList<byte[]> pagesPng, int rasterDpi, int copies, CancellationToken cancellationToken = default)
        {
            if (FailWith is null)
            {
                Jobs.Add((printerName, pagesPng, copies));
            }

            return Task.FromResult(FailWith);
        }
    }
}
