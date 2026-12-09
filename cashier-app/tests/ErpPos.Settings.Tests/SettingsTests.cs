using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.Settings.Domain;
using ErpPos.Settings.Infrastructure;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Settings.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly ErpPosDbContext _db;
    private readonly SettingsService _settings;
    private readonly DocumentNumbering _numbering;
    private readonly string _files = Path.Combine(Path.GetTempPath(), "erppos-tests-" + Guid.NewGuid());

    public SettingsTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new SettingsModel()]);
        var company = new Company("Demo Lda", "MZN", "pt");
        _db.Add(company);
        _db.Add(new Branch(company.Id, "B01", "Maputo Centro", "UTC"));
        _db.SaveChanges();
        _settings = new SettingsService(_db, new FileStore(_files));
        _settings.EnsureDefaultsAsync().GetAwaiter().GetResult();
        _numbering = new DocumentNumbering(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        if (Directory.Exists(_files))
        {
            Directory.Delete(_files, recursive: true);
        }
    }

    [Fact]
    public async Task NumbersAreSequentialPerTypeAndYear()
    {
        var day = new DateOnly(2026, 11, 26);
        Assert.Equal("FT00001", await _numbering.NextAsync("invoice", day));
        Assert.Equal("FT00002", await _numbering.NextAsync("invoice", day));
        Assert.Equal("NC00001", await _numbering.NextAsync("credit_note", day));
        Assert.Equal("FT00001", await _numbering.NextAsync("invoice", new DateOnly(2027, 1, 2))); // new year restarts
    }

    [Fact]
    public async Task EachTillHasItsOwnPosSeries()
    {
        var day = new DateOnly(2026, 11, 26);
        var till1 = Guid.NewGuid();
        var till2 = Guid.NewGuid();
        Assert.Equal("#PDV00001", await _numbering.NextAsync("pos_cash_sale", day, till1));
        Assert.Equal("#PDV00001", await _numbering.NextAsync("pos_cash_sale", day, till2));
        Assert.Equal("#PDV00002", await _numbering.NextAsync("pos_cash_sale", day, till1));
    }

    [Fact]
    public async Task ChangedPrefixAppliesToNextNumbers()
    {
        var day = new DateOnly(DateTime.Today.Year, 1, 10);
        Assert.Equal("FT00001", await _numbering.NextAsync("invoice", day));
        Assert.True((await _settings.SaveNumberingAsync(new SaveNumberingRequest("invoice", "FT A/", 4))).Success);
        Assert.Equal("FT A/0002", await _numbering.NextAsync("invoice", day));

        var row = (await _settings.ListNumberingAsync()).Single(n => n.DocumentType == "invoice");
        Assert.Equal("FT A/0003", row.Example);
    }

    [Fact]
    public async Task DefaultTaxesAreSeeded()
    {
        var taxes = await _settings.ListTaxesAsync();
        Assert.Contains(taxes, t => t.Code == "IVA16" && t.RatePercent == 16m);
        Assert.Contains(taxes, t => t.Code == "ISENTO" && t.RatePercent == 0m);
    }

    [Fact]
    public async Task TaxRulesAreChecked()
    {
        Assert.Equal("tax.rate", (await _settings.SaveTaxAsync(null, new SaveTaxRequest("X", "X", 120m, 0, true))).ErrorCode);
        Assert.Equal("tax.code_taken", (await _settings.SaveTaxAsync(null, new SaveTaxRequest("iva16", "Dup", 16m, 0, true))).ErrorCode);
        Assert.True((await _settings.SaveTaxAsync(null, new SaveTaxRequest("IVA5", "IVA 5%", 5m, 0, true))).Success);
    }

    [Fact]
    public async Task LastActiveBranchCannotBeClosed()
    {
        var branch = (await _settings.ListBranchesAsync()).Single();
        var result = await _settings.SaveBranchAsync(branch.Id,
            new SaveBranchRequest("B01", "Maputo Centro", null, "UTC", true, false, IsActive: false));
        Assert.Equal("branch.last", result.ErrorCode);
    }

    [Fact]
    public async Task BranchCodesAreUnique()
    {
        var result = await _settings.SaveBranchAsync(null, new SaveBranchRequest("b01", "Other", null, "UTC", true, false, true));
        Assert.Equal("branch.code_taken", result.ErrorCode);
    }

    [Fact]
    public async Task LogoMustBeAnImage()
    {
        Assert.Equal("logo.type", (await _settings.SaveLogoAsync(new LogoUpload("x.txt", Convert.ToBase64String("hello"u8.ToArray())))).ErrorCode);

        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        Assert.True((await _settings.SaveLogoAsync(new LogoUpload("logo.png", Convert.ToBase64String(png)))).Success);
        Assert.True((await _settings.GetCompanyAsync())!.HasLogo);
    }

    [Fact]
    public async Task AccentColourMustBeHex()
    {
        var c = (await _settings.GetCompanyAsync())!;
        Assert.Equal("company.color", (await _settings.SaveCompanyAsync(c with { AccentColor = "blue" })).ErrorCode);
        Assert.True((await _settings.SaveCompanyAsync(c with { AccentColor = "#0A5C36", Phone = "+258 84 000 0000" })).Success);
    }
}
