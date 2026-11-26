using ErpPos.Hrm.Contracts;
using ErpPos.Hrm.Domain;
using ErpPos.Hrm.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Hrm.Tests;

public sealed class EmployeeTests : IDisposable
{
    private static readonly Guid Maputo = Guid.NewGuid();
    private static readonly byte[] Pdf = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31];

    private readonly ErpPosDbContext _db;
    private readonly EmployeeService _employees;
    private readonly HrmSetupService _setup;
    private readonly string _files = Path.Combine(Path.GetTempPath(), "erppos-hrm-" + Guid.NewGuid());

    public EmployeeTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new HrmModel()]);
        _employees = new EmployeeService(_db, new FakeNumbering(), new FakeBranches(), new FileStore(_files), new SystemClock());
        _setup = new HrmSetupService(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        if (Directory.Exists(_files))
        {
            Directory.Delete(_files, recursive: true);
        }
    }

    private static SaveEmployeeRequest Request(string name = "Maria Langa", string? code = null, Guid? branch = null) =>
        new(code, name, new DateOnly(1990, 5, 1), 2, "+258 84 000 0000", "maria@example.com", "Av. 24 de Julho", "400 123 456",
            "INSS-1", "bi 123", 2, branch ?? Maputo, null, null, new DateOnly(2024, 1, 15), null, true, null, "17", "BCI", "Baixa",
            "Maria Langa", "000123", "0008 0000 0123 4567 8910 1", null);

    [Fact]
    public async Task NewEmployeeGetsTheNextNumberAndCleanedFields()
    {
        var result = await _employees.SaveAsync(null, Request());

        Assert.True(result.Success, result.ErrorMessage);
        var e = await _employees.GetAsync(result.Id!.Value);
        Assert.Equal("EMP00001", e!.Code);
        Assert.Equal("400123456", e.TaxNumber);
        Assert.Equal("BI 123", e.IdDocumentNumber);
        Assert.Equal("000800000123456789101", e.Nib);
    }

    [Fact]
    public async Task ManualNumbersMustBeUnique()
    {
        await _employees.SaveAsync(null, Request(code: "E-7"));
        var second = await _employees.SaveAsync(null, Request("João Mabunda", code: "e-7"));

        Assert.Equal("employee.code_taken", second.ErrorCode);
    }

    [Theory]
    [InlineData("12345", "employee.nuit")]
    public async Task NuitMustHaveNineDigits(string nuit, string error)
    {
        var result = await _employees.SaveAsync(null, Request() with { TaxNumber = nuit });
        Assert.Equal(error, result.ErrorCode);
    }

    [Fact]
    public async Task OtherValidationRules()
    {
        Assert.Equal("employee.name", (await _employees.SaveAsync(null, Request(" "))).ErrorCode);
        Assert.Equal("employee.branch", (await _employees.SaveAsync(null, Request(branch: Guid.NewGuid()))).ErrorCode);
        Assert.Equal("employee.email", (await _employees.SaveAsync(null, Request() with { Email = "not-an-email" })).ErrorCode);
        Assert.Equal("employee.leave_date", (await _employees.SaveAsync(null, Request() with { LeaveDate = new DateOnly(2023, 1, 1) })).ErrorCode);
        Assert.Equal("employee.birth", (await _employees.SaveAsync(null, Request() with { BirthDate = DateOnly.FromDateTime(DateTime.Today) })).ErrorCode);
        Assert.Equal("employee.nib", (await _employees.SaveAsync(null, Request() with { Nib = "12-34" })).ErrorCode);
    }

    [Fact]
    public async Task AUserCanBeLinkedToOnlyOneEmployee()
    {
        var user = Guid.NewGuid();
        await _employees.SaveAsync(null, Request() with { UserId = user });
        var second = await _employees.SaveAsync(null, Request("João Mabunda") with { UserId = user });

        Assert.Equal("employee.user_taken", second.ErrorCode);
    }

    [Fact]
    public async Task APastLeaveDateEndsEmployment()
    {
        var id = (await _employees.SaveAsync(null, Request())).Id!.Value;
        await _employees.SaveAsync(id, Request() with { LeaveDate = new DateOnly(2025, 6, 30) });

        Assert.False((await _employees.GetAsync(id))!.IsActive);
        Assert.Empty(await _employees.ListAsync(null, null, null, includeInactive: false));
        Assert.Single(await _employees.ListAsync(null, null, null, includeInactive: true));
    }

    [Fact]
    public async Task JobTitleMustBelongToTheChosenDepartment()
    {
        var kitchen = (await _setup.SaveDepartmentAsync(null, new SaveDepartmentRequest("Cozinha", true))).Id!.Value;
        var sales = (await _setup.SaveDepartmentAsync(null, new SaveDepartmentRequest("Vendas", true))).Id!.Value;
        var chef = (await _setup.SaveDesignationAsync(null, new SaveDesignationRequest("Chefe", kitchen, true))).Id!.Value;

        var wrong = await _employees.SaveAsync(null, Request() with { DepartmentId = sales, DesignationId = chef });
        var right = await _employees.SaveAsync(null, Request() with { DepartmentId = kitchen, DesignationId = chef });

        Assert.Equal("employee.designation", wrong.ErrorCode);
        Assert.True(right.Success);
        Assert.Equal(1, (await _setup.ListDepartmentsAsync()).Single(d => d.Name == "Cozinha").Employees);
    }

    [Fact]
    public async Task SetupNamesAreUnique()
    {
        await _setup.SaveDepartmentAsync(null, new SaveDepartmentRequest("Cozinha", true));
        Assert.Equal("setup.name_taken", (await _setup.SaveDepartmentAsync(null, new SaveDepartmentRequest(" Cozinha ", true))).ErrorCode);
    }

    [Fact]
    public async Task RequiredDocumentsAreTrackedUntilUploaded()
    {
        var contract = (await _setup.SaveDocumentTypeAsync(null, new SaveDocumentTypeRequest("Contrato", true, true))).Id!.Value;
        await _setup.SaveDocumentTypeAsync(null, new SaveDocumentTypeRequest("Foto", false, true));
        var id = (await _employees.SaveAsync(null, Request())).Id!.Value;

        Assert.Equal(["Contrato"], (await _employees.GetAsync(id))!.MissingDocumentTypes);
        Assert.Equal(1, (await _employees.ListAsync(null, null, null, false)).Single().MissingDocuments);

        var upload = await _employees.UploadDocumentAsync(id, new UploadEmployeeDocumentRequest(contract, @"..\..\contrato.pdf", Convert.ToBase64String(Pdf), null));

        Assert.True(upload.Success, upload.ErrorMessage);
        Assert.Empty((await _employees.GetAsync(id))!.MissingDocumentTypes);
        var doc = Assert.Single(await _employees.ListDocumentsAsync(id));
        Assert.Equal("contrato.pdf", doc.FileName);
        Assert.Equal("application/pdf", doc.ContentType);
        var file = await _employees.ReadDocumentAsync(id, doc.Id);
        Assert.Equal(Pdf, file!.Value.Bytes);

        await _employees.DeleteDocumentAsync(id, doc.Id);
        Assert.Equal(["Contrato"], (await _employees.GetAsync(id))!.MissingDocumentTypes);
    }

    [Fact]
    public async Task UploadsMustBePdfOrImages()
    {
        var type = (await _setup.SaveDocumentTypeAsync(null, new SaveDocumentTypeRequest("Contrato", true, true))).Id!.Value;
        var id = (await _employees.SaveAsync(null, Request())).Id!.Value;

        var exe = await _employees.UploadDocumentAsync(id, new UploadEmployeeDocumentRequest(type, "x.pdf", Convert.ToBase64String([0x4D, 0x5A, 0x90]), null));

        Assert.Equal("document.format", exe.ErrorCode);
    }

    [Fact]
    public async Task SearchFindsByNameCodeAndNuit()
    {
        await _employees.SaveAsync(null, Request());
        await _employees.SaveAsync(null, Request("João Mabunda") with { TaxNumber = "500000001" });

        Assert.Single(await _employees.ListAsync("Mabunda", null, null, false));
        Assert.Single(await _employees.ListAsync("500000001", null, null, false));
        Assert.Single(await _employees.ListAsync("EMP00001", null, null, false));
    }

    private sealed class FakeNumbering : IDocumentNumbering
    {
        private int _next;

        public Task<string> NextAsync(string documentType, DateOnly businessDate, Guid? tillId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult($"EMP{++_next:00000}");
    }

    private sealed class FakeBranches : IBranchDirectory
    {
        public Task<IReadOnlyList<BranchSummary>> ListActiveAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BranchSummary>>([new BranchSummary(Maputo, "B01", "Maputo", true, false)]);
    }
}
