using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.Settings.Domain;
using ErpPos.Settings.Infrastructure;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Settings.Tests;

public sealed class DevicePrinterTests : IDisposable
{
    private static readonly Guid Till1 = Ids.New();
    private static readonly Guid Office = Ids.New();

    private readonly ErpPosDbContext _db;
    private readonly DevicePrinterService _service;

    public DevicePrinterTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new SettingsModel()]);
        _db.Add(new SharedPrinter("HP LaserJet") { IsShared = true });
        _db.Add(new SharedPrinter("Old printer") { IsShared = false });
        _db.SaveChanges();
        _service = new DevicePrinterService(_db);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task NewPcHasEverySlotOnDefault()
    {
        var slots = await _service.GetAsync(Till1);

        Assert.Equal(PrintSlots.All.Count, slots.Count);
        Assert.All(slots, s => Assert.Equal(PrintTargetKind.Default, s.Kind));
    }

    [Fact]
    public async Task EachPcKeepsItsOwnPrinters()
    {
        await _service.SaveAsync(Till1, new DevicePrinterDto(PrintSlots.PosReceipt, PrintTargetKind.ThisPc, "EPSON TM-T20", true, 1, true));

        var till = (await _service.GetAsync(Till1)).Single(s => s.Slot == PrintSlots.PosReceipt);
        var office = (await _service.GetAsync(Office)).Single(s => s.Slot == PrintSlots.PosReceipt);

        Assert.Equal(PrintTargetKind.ThisPc, till.Kind);
        Assert.Equal("EPSON TM-T20", till.PrinterName);
        Assert.True(till.Silent);
        Assert.True(till.AutoPrint);
        Assert.Equal(PrintTargetKind.Default, office.Kind);
    }

    [Fact]
    public async Task SavingAgainUpdatesTheSameRow()
    {
        await _service.SaveAsync(Till1, new DevicePrinterDto(PrintSlots.Sales, PrintTargetKind.Server, "HP LaserJet", false, 2, false));
        await _service.SaveAsync(Till1, new DevicePrinterDto(PrintSlots.Sales, PrintTargetKind.Default, "ignored", true, 99, false));

        var sales = (await _service.GetAsync(Till1)).Single(s => s.Slot == PrintSlots.Sales);
        Assert.Equal(PrintTargetKind.Default, sales.Kind);
        Assert.Null(sales.PrinterName);
        Assert.False(sales.Silent);
        Assert.Equal(PrinterService.MaxCopies, sales.Copies);
        Assert.Single(_db.Set<DevicePrinter>());
    }

    [Fact]
    public async Task ServerTargetMustBeShared()
    {
        var result = await _service.SaveAsync(Till1, new DevicePrinterDto(PrintSlots.Sales, PrintTargetKind.Server, "Old printer", false, 1, false));

        Assert.Equal("printer.not_shared", result.ErrorCode);
    }

    [Fact]
    public async Task UnknownSlotAndMissingPrinterAreRejected()
    {
        Assert.Equal("printer.slot", (await _service.SaveAsync(Till1, new DevicePrinterDto("nope", PrintTargetKind.Default, null, false, 1, false))).ErrorCode);
        Assert.Equal("printer.target", (await _service.SaveAsync(Till1, new DevicePrinterDto(PrintSlots.Sales, PrintTargetKind.ThisPc, " ", false, 1, false))).ErrorCode);
    }

    [Theory]
    [InlineData("invoice", PrintSlots.Sales)]
    [InlineData("quotation", PrintSlots.Sales)]
    [InlineData("bill", PrintSlots.Purchases)]
    [InlineData("pos_cash_sale", PrintSlots.PosReceipt)]
    [InlineData("pos_bill", PrintSlots.PosBill)]
    [InlineData("stock_transfer", PrintSlots.Inventory)]
    [InlineData("something_new", PrintSlots.A4Default)]
    public void DocumentTypesMapToSlots(string type, string slot) => Assert.Equal(slot, PrintSlots.ForDocumentType(type));

    [Fact]
    public void EachSlotFallsBackToTheDefaultOfItsPaper()
    {
        Assert.Equal(PrintSlots.RollDefault, PrintSlots.DefaultFor(PrintSlots.KitchenTicket));
        Assert.Equal(PrintSlots.A4Default, PrintSlots.DefaultFor(PrintSlots.Reports));
    }
}
