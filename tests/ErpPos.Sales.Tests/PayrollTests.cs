using ErpPos.Accounting.Domain;
using ErpPos.Accounting.Infrastructure;
using ErpPos.Hrm.Contracts;
using ErpPos.Hrm.Domain;
using ErpPos.Hrm.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Domain;
using ErpPos.Treasury.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Tests;

/// <summary>Payroll (PHASE-07): erp-saas arithmetic (IRPS table, INSS, burden modes), accrual on approval, payment through treasury.</summary>
public sealed class PayrollTests : IDisposable
{
    private static readonly DateOnly Month = new(2026, 3, 1);
    private readonly ErpPosDbContext _db;
    private readonly PayrollService _payroll;
    private readonly Guid _branch = Guid.NewGuid();
    private readonly MoneyAccount _bank;

    public PayrollTests()
    {
        var clock = new SystemClock();
        var actor = new TillActor(Guid.NewGuid());
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new SaveHookInterceptor([new PostingHook(clock, actor)]), new AuditInterceptor(clock, actor))
            .Options;
        _db = new ErpPosDbContext(options, [new HrmModel(), new TreasuryModel(), new AccountingModel()]);
        new AccountingService(_db, clock, actor).EnsureDefaultsAsync().GetAwaiter().GetResult();
        var numbering = new FakeNumbering();
        _payroll = new PayrollService(_db, numbering, new CashDesk(_db, numbering, clock, actor), clock, actor);
        _payroll.EnsureDefaultsAsync().GetAwaiter().GetResult();
        _bank = new MoneyAccount("BNK", "Bank", MoneyAccountKind.Bank) { BranchId = _branch };
        _db.Add(_bank);
        _db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private decimal Bal(string code)
    {
        var ids = _db.Set<LedgerAccount>().AsNoTracking().Where(a => a.Code == code || a.Code.StartsWith(code + ".")).Select(a => a.Id).ToList();
        return _db.Set<JournalLine>().AsNoTracking().Where(l => ids.Contains(l.AccountId)).AsEnumerable().Sum(l => l.Debit - l.Credit);
    }

    private void AssertBooksBalance() =>
        Assert.Equal(0m, _db.Set<JournalLine>().AsNoTracking().AsEnumerable().Sum(l => l.Debit - l.Credit));

    private async Task<Employee> Hire(decimal basic, int dependants = 0, PayComponentDto[]? components = null, LoanDto[]? loans = null)
    {
        var e = new Employee("E" + Random.Shared.Next(1000, 9999), "Ana Silva", _branch, new DateOnly(2025, 1, 1)) { Dependants = dependants, IsActive = true };
        _db.Add(e);
        await _db.SaveChangesAsync();
        Assert.True((await _payroll.SaveSalaryAsync(e.Id, new SaveSalarySetupRequest(basic, null, false, components ?? [], loans ?? []))).Success);
        return e;
    }

    [Theory]
    [InlineData(25_000, 0, 612.50)] // the worked example of the official table
    [InlineData(20_000, 0, 0)] // below the first band
    [InlineData(21_000, 1, 25)]
    [InlineData(21_000, 3, 0)] // "–": nothing withheld
    [InlineData(150_000, 5, 29_905)] // 28 225 + 5 250 × 0.32
    [InlineData(32_750, 2, 1_700)]
    public void IrpsFollowsThe2014Table(decimal gross, int dependants, decimal expected) =>
        Assert.Equal(expected, PayrollCalculator.Irps(gross, dependants, PayrollCalculator.Table2014()));

    [Fact]
    public async Task RunCalculatesLikeErpSaasAccruesOnApprovalAndClearsOnPayment()
    {
        var e = await Hire(25_000, 0,
            [new PayComponentDto(null, (int)PayComponentKind.Allowance, "Transport", false, 2_000, 0, 0, 0, null),
             new PayComponentDto(null, (int)PayComponentKind.Deduction, "Union", false, 500, 0, 0, 0, null)],
            [new LoanDto(null, "Car loan", 3_000, 1_000, Month, 0)]);

        var created = await _payroll.CreateRunAsync(new CreatePayrollRunRequest(Month.AddDays(10), null));
        Assert.True(created.Success, created.ErrorMessage);
        var run = (await _payroll.GetRunAsync(created.Id!.Value))!;
        var slip = Assert.Single(run.Payslips);
        Assert.Equal(27_000m, slip.Gross);
        Assert.Equal(1_000m, slip.Loans);
        Assert.Equal(500m, slip.Deductions);
        Assert.Equal(765m, slip.InssEmployee); // 3 % of 25 500 (net before statutory, as erp-saas)
        Assert.Equal(1_020m, slip.InssEmployer);
        Assert.Equal(912.50m, slip.Irps); // 200 + (27 000 − 22 250) × 0.15
        Assert.Equal(23_822.50m, slip.Net);
        Assert.Equal(0m, Bal("631")); // nothing posted while a draft

        Assert.True((await _payroll.ApproveAsync(run.Run.Id)).Success);
        Assert.Equal(27_000m, Bal("631"));
        Assert.Equal(1_020m, Bal("635"));
        Assert.Equal(-1_785m, Bal("4451"));
        Assert.Equal(-912.50m, Bal("4441"));
        Assert.Equal(-23_822.50m, Bal("453"));
        Assert.Equal(-1_000m, Bal("452"));
        Assert.Equal(-500m, Bal("454"));
        AssertBooksBalance();
        Assert.Equal(1_000m, _db.Set<EmployeeLoan>().AsNoTracking().Single(l => l.EmployeeId == e.Id).Repaid);

        Assert.True((await _payroll.PayAsync(run.Run.Id, new PayPayrollRequest(_bank.Id, Month.AddMonths(1), null))).Success);
        Assert.True((await _payroll.PayStatutoryAsync(run.Run.Id, new PayStatutoryRequest("irps", _bank.Id, Month.AddMonths(1).AddDays(9), null))).Success);
        Assert.True((await _payroll.PayStatutoryAsync(run.Run.Id, new PayStatutoryRequest("inss", _bank.Id, Month.AddMonths(1).AddDays(9), null))).Success);
        Assert.Equal(0m, Bal("453"));
        Assert.Equal(0m, Bal("4441"));
        Assert.Equal(0m, Bal("4451"));
        AssertBooksBalance();
        Assert.Equal(-(23_822.50m + 912.50m + 1_785m),
            _db.Set<MoneyMovement>().AsNoTracking().Where(m => m.AccountId == _bank.Id).AsEnumerable().Sum(m => m.SignedAmount));
        Assert.Equal(2, (await _payroll.GetRunAsync(run.Run.Id))!.Run.Status);
        Assert.False((await _payroll.ReopenAsync(run.Run.Id)).Success); // paid: cannot go back

        var report = await _payroll.TaxReportAsync(Month.Year, Month.Month);
        Assert.Equal(912.50m, report.Irps);
        Assert.Equal(25_500m, Assert.Single(report.Rows).InssBase);
    }

    [Fact]
    public async Task CompanyPaysAllBooksInssAndIrpsAsCost()
    {
        Assert.True((await _payroll.SaveSettingsAsync(new PayrollSettingsDto((int)PayrollBurden.CompanyPaysAll, 3, 4))).Success);
        await Hire(25_000);
        var id = (await _payroll.CreateRunAsync(new CreatePayrollRunRequest(Month, null))).Id!.Value;
        var slip = Assert.Single((await _payroll.GetRunAsync(id))!.Payslips);
        Assert.Equal(0m, slip.InssEmployee);
        Assert.Equal(1_750m, slip.InssEmployer); // 3 % + 4 % of 25 000
        Assert.Equal(0m, slip.Irps);
        Assert.Equal(612.50m, slip.CompanyCovered);
        Assert.Equal(25_000m, slip.Net);

        Assert.True((await _payroll.ApproveAsync(id)).Success);
        Assert.Equal(1_750m + 612.50m, Bal("635"));
        Assert.Equal(-612.50m, Bal("4441"));
        AssertBooksBalance();
    }

    [Fact]
    public async Task ReopenReversesAccrualAndLoanInstalments()
    {
        var e = await Hire(30_000, 2, loans: [new LoanDto(null, "Advance", 2_000, 500, Month, 0)]);
        var id = (await _payroll.CreateRunAsync(new CreatePayrollRunRequest(Month, null))).Id!.Value;
        Assert.True((await _payroll.ApproveAsync(id)).Success);
        Assert.Equal(30_000m, Bal("631"));
        Assert.Equal(500m, _db.Set<EmployeeLoan>().AsNoTracking().Single(l => l.EmployeeId == e.Id).Repaid);

        Assert.True((await _payroll.ReopenAsync(id)).Success);
        Assert.Equal(0m, Bal("631"));
        Assert.Equal(0m, Bal("453"));
        Assert.Equal(0m, _db.Set<EmployeeLoan>().AsNoTracking().Single(l => l.EmployeeId == e.Id).Repaid);
        AssertBooksBalance();

        Assert.False((await _payroll.CreateRunAsync(new CreatePayrollRunRequest(Month, null))).Success); // one run per month
        Assert.True((await _payroll.DeleteRunAsync(id)).Success);
        Assert.True((await _payroll.CreateRunAsync(new CreatePayrollRunRequest(Month, null))).Success);
    }
}
