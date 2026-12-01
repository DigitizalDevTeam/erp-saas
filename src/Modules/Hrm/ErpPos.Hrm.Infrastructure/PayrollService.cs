using ErpPos.Hrm.Contracts;
using ErpPos.Hrm.Domain;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Hrm.Infrastructure;

/// <summary>
/// Payroll (erp-saas Payroll / Payslip): salary setup, monthly runs calculated like erp-saas, approval (the accounting
/// module posts the accrual), payment of net pay and of IRPS / INSS through treasury, and the monthly tax report.
/// </summary>
public sealed class PayrollService(ErpPosDbContext db, IDocumentNumbering numbering, ITreasuryGateway treasury, IClock clock, ICurrentActor actor)
{
    public const string RunSource = "hrm_payroll";
    public const string PayslipSource = "hrm_payslip";

    // Payslip line kinds besides the PayComponentKind values.
    public const int LineBasic = 10;
    public const int LineLoan = 11;
    public const int LineIrps = 12;
    public const int LineInssEmployee = 13;
    public const int LineInssEmployer = 14;
    public const int LineCompanyIrps = 15;

    private static DateOnly MonthOf(DateOnly d) => new(d.Year, d.Month, 1);

    // ---- settings & IRPS table --------------------------------------------------------------

    public async Task<PayrollSettings> SettingsAsync(CancellationToken ct = default) =>
        await db.Set<PayrollSettings>().AsNoTracking().FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? new PayrollSettings();

    public async Task<PayrollSettingsDto> GetSettingsAsync(CancellationToken ct = default)
    {
        var s = await SettingsAsync(ct).ConfigureAwait(false);
        return new PayrollSettingsDto((int)s.Burden, s.InssEmployeePct, s.InssEmployerPct);
    }

    public async Task<HrmResult> SaveSettingsAsync(PayrollSettingsDto r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (!Enum.IsDefined(typeof(PayrollBurden), r.Burden) || r.InssEmployeePct is < 0 or > 50 || r.InssEmployerPct is < 0 or > 50)
        {
            return HrmResult.Fail("payroll.settings_invalid", "Check the burden mode and the INSS rates.");
        }

        var s = await db.Set<PayrollSettings>().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (s is null)
        {
            s = new PayrollSettings();
            db.Add(s);
        }

        (s.Burden, s.InssEmployeePct, s.InssEmployerPct) = ((PayrollBurden)r.Burden, r.InssEmployeePct, r.InssEmployerPct);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(s.Id);
    }

    /// <summary>Adds the official 2014 IRPS table when no table exists yet (startup).</summary>
    public async Task EnsureDefaultsAsync(CancellationToken ct = default)
    {
        if (!await db.Set<IrpsTableRow>().AnyAsync(ct).ConfigureAwait(false))
        {
            db.AddRange(PayrollCalculator.Table2014());
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<IrpsTableRow>> TableOnAsync(DateOnly date, CancellationToken ct = default)
    {
        var all = await db.Set<IrpsTableRow>().AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        return PayrollCalculator.TableOn(all.Count > 0 ? all : PayrollCalculator.Table2014(), date);
    }

    public async Task<IReadOnlyList<IrpsRowDto>> IrpsTableAsync(DateOnly? on, CancellationToken ct = default) =>
        (await TableOnAsync(on ?? DateOnly.FromDateTime(clock.UtcNow.UtcDateTime), ct).ConfigureAwait(false))
            .OrderBy(r => r.SalaryFrom)
            .Select(r => new IrpsRowDto(r.ValidFrom, r.SalaryFrom, r.Base0, r.Base1, r.Base2, r.Base3, r.Base4Plus, r.Coefficient)).ToList();

    // ---- salary setup -----------------------------------------------------------------------

    public async Task<SalarySetupDto?> GetSalaryAsync(Guid employeeId, CancellationToken ct = default)
    {
        var e = await db.Set<Employee>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == employeeId && !x.IsDeleted, ct).ConfigureAwait(false);
        if (e is null)
        {
            return null;
        }

        var components = await db.Set<PayComponent>().AsNoTracking().Where(c => c.EmployeeId == employeeId).OrderBy(c => c.Kind).ThenBy(c => c.Name)
            .ToListAsync(ct).ConfigureAwait(false);
        var loans = await db.Set<EmployeeLoan>().AsNoTracking().Where(l => l.EmployeeId == employeeId).OrderBy(l => l.FirstMonth).ToListAsync(ct).ConfigureAwait(false);
        return new SalarySetupDto(e.Id, e.Code, e.FullName, e.BasicSalary, e.CostCentreId, e.InssCompanyPaysAll, e.Dependants,
            components.Select(c => new PayComponentDto(c.Id, (int)c.Kind, c.Name, c.IsPercent, c.Amount, c.Days, c.Hours, c.Rate, c.Month)).ToList(),
            loans.Select(l => new LoanDto(l.Id, l.Name, l.Principal, l.Installment, l.FirstMonth, l.Repaid)).ToList());
    }

    public async Task<HrmResult> SaveSalaryAsync(Guid employeeId, SaveSalarySetupRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var e = await db.Set<Employee>().FirstOrDefaultAsync(x => x.Id == employeeId && !x.IsDeleted, ct).ConfigureAwait(false);
        if (e is null)
        {
            return HrmResult.Fail("employee.not_found", "Employee not found.");
        }

        if (r.BasicSalary < 0)
        {
            return HrmResult.Fail("payroll.salary_negative", "The salary cannot be negative.");
        }

        foreach (var c in r.Components)
        {
            if (string.IsNullOrWhiteSpace(c.Name) || !Enum.IsDefined(typeof(PayComponentKind), c.Kind) || c.Amount < 0 || c.Days < 0 || c.Hours < 0 || c.Rate < 0)
            {
                return HrmResult.Fail("payroll.component_invalid", "Every pay item needs a name and amounts that are not negative.");
            }
        }

        foreach (var l in r.Loans)
        {
            if (string.IsNullOrWhiteSpace(l.Name) || l.Principal <= 0 || l.Installment <= 0)
            {
                return HrmResult.Fail("payroll.loan_invalid", "Every loan needs a name, an amount and a monthly instalment.");
            }
        }

        (e.BasicSalary, e.CostCentreId, e.InssCompanyPaysAll) = (Math.Round(r.BasicSalary, 2), r.CostCentreId, r.InssCompanyPaysAll);

        var components = await db.Set<PayComponent>().Where(c => c.EmployeeId == employeeId).ToListAsync(ct).ConfigureAwait(false);
        db.RemoveRange(components.Where(c => r.Components.All(x => x.Id != c.Id)));
        foreach (var c in r.Components)
        {
            var row = components.FirstOrDefault(x => x.Id == c.Id);
            if (row is null)
            {
                row = new PayComponent(employeeId, (PayComponentKind)c.Kind, c.Name.Trim());
                db.Add(row);
            }

            (row.Kind, row.Name, row.IsPercent, row.Amount, row.Days, row.Hours, row.Rate, row.Month) =
                ((PayComponentKind)c.Kind, c.Name.Trim(), c.IsPercent, c.Amount, c.Days, c.Hours, c.Rate, c.Month is { } m ? MonthOf(m) : null);
        }

        var loans = await db.Set<EmployeeLoan>().Where(l => l.EmployeeId == employeeId).ToListAsync(ct).ConfigureAwait(false);
        foreach (var gone in loans.Where(l => r.Loans.All(x => x.Id != l.Id)))
        {
            if (gone.Repaid != 0)
            {
                return HrmResult.Fail("payroll.loan_in_use", $"The loan \"{gone.Name}\" already has instalments deducted; it cannot be removed.");
            }

            db.Remove(gone);
        }

        foreach (var l in r.Loans)
        {
            var row = loans.FirstOrDefault(x => x.Id == l.Id);
            if (row is null)
            {
                db.Add(new EmployeeLoan(employeeId, l.Name.Trim(), l.Principal, l.Installment, MonthOf(l.FirstMonth)));
                continue;
            }

            if (l.Principal < row.Repaid)
            {
                return HrmResult.Fail("payroll.loan_below_repaid", $"The loan \"{row.Name}\" cannot be less than what was already repaid.");
            }

            (row.Name, row.Principal, row.Installment, row.FirstMonth) = (l.Name.Trim(), l.Principal, l.Installment, MonthOf(l.FirstMonth));
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(e.Id);
    }

    // ---- runs -------------------------------------------------------------------------------

    public async Task<IReadOnlyList<PayrollRunDto>> ListRunsAsync(int? year, CancellationToken ct = default)
    {
        var q = db.Set<PayrollRun>().AsNoTracking();
        if (year is { } y)
        {
            q = q.Where(r => r.Period.Year == y);
        }

        var runs = await q.OrderByDescending(r => r.Period).Take(240).ToListAsync(ct).ConfigureAwait(false);
        var ids = runs.Select(r => r.Id).ToList();
        var slips = await db.Set<Payslip>().AsNoTracking().Where(p => ids.Contains(p.RunId)).Select(p => new { p.RunId, p.Net, p.Paid })
            .ToListAsync(ct).ConfigureAwait(false);
        return runs.Select(r =>
        {
            var mine = slips.Where(s => s.RunId == r.Id).ToList();
            return ToDto(r, mine.Count, mine.Where(s => s.Paid).Sum(s => s.Net));
        }).ToList();
    }

    private static PayrollRunDto ToDto(PayrollRun r, int employees, decimal paid) =>
        new(r.Id, r.Period, (int)r.Status, employees, r.Gross, r.InssEmployee, r.InssEmployer, r.Irps, r.CompanyCovered, r.Net, paid, r.IrpsPaid, r.InssPaid, r.ApprovedAtUtc);

    public async Task<PayrollRunDetailDto?> GetRunAsync(Guid id, CancellationToken ct = default)
    {
        var run = await db.Set<PayrollRun>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct).ConfigureAwait(false);
        if (run is null)
        {
            return null;
        }

        var slips = await PayslipsAsync([id], null, ct).ConfigureAwait(false);
        return new PayrollRunDetailDto(ToDto(run, slips.Count, slips.Where(s => s.Paid).Sum(s => s.Net)), slips);
    }

    public async Task<IReadOnlyList<PayslipDto>> PayslipsAsync(IReadOnlyCollection<Guid> runIds, Guid? payslipId = null, CancellationToken ct = default)
    {
        var slips = await db.Set<Payslip>().AsNoTracking().Where(p => runIds.Contains(p.RunId) || p.Id == payslipId).ToListAsync(ct).ConfigureAwait(false);
        var ids = slips.Select(s => s.Id).ToList();
        var lines = (await db.Set<PayslipLine>().AsNoTracking().Where(l => ids.Contains(l.PayslipId)).ToListAsync(ct).ConfigureAwait(false)).ToLookup(l => l.PayslipId);
        var empIds = slips.Select(s => s.EmployeeId).Distinct().ToList();
        var employees = await db.Set<Employee>().AsNoTracking().Where(e => empIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct).ConfigureAwait(false);
        return slips.Select(s =>
            {
                var e = employees.GetValueOrDefault(s.EmployeeId);
                return new PayslipDto(s.Id, s.EmployeeId, e?.Code ?? "", e?.FullName ?? "", s.BranchId, s.Dependants, s.Basic, s.Gross, s.Loans, s.Deductions,
                    s.InssEmployee, s.InssEmployer, s.Irps, s.CompanyCovered, s.Net, s.Paid,
                    lines[s.Id].OrderBy(l => l.Kind).Select(l => new PayslipLineDto(l.Kind, l.Name, l.Amount)).ToList());
            })
            .OrderBy(s => s.FullName).ToList();
    }

    public async Task<HrmResult> CreateRunAsync(CreatePayrollRunRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var period = MonthOf(r.Period);
        if (await db.Set<PayrollRun>().AnyAsync(x => x.Period == period && (x.BranchId == null || r.BranchId == null || x.BranchId == r.BranchId), ct).ConfigureAwait(false))
        {
            return HrmResult.Fail("payroll.run_exists", "This month already has a payroll for these employees.");
        }

        var run = new PayrollRun(period, r.BranchId) { Number = await numbering.NextAsync("payroll_run", period.AddMonths(1).AddDays(-1), null, ct).ConfigureAwait(false) };
        db.Add(run);
        var error = await CalculateAsync(run, ct).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(run.Id);
    }

    public async Task<HrmResult> RecalculateAsync(Guid id, CancellationToken ct = default)
    {
        var run = await db.Set<PayrollRun>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (run is null)
        {
            return HrmResult.Fail("payroll.not_found", "Payroll not found.");
        }

        if (run.Status != PayrollRunStatus.Draft)
        {
            return HrmResult.Fail("payroll.not_draft", "Only a draft payroll can be recalculated. Reopen it first.");
        }

        var error = await CalculateAsync(run, ct).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(run.Id);
    }

    public async Task<HrmResult> DeleteRunAsync(Guid id, CancellationToken ct = default)
    {
        var run = await db.Set<PayrollRun>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (run is null)
        {
            return HrmResult.Fail("payroll.not_found", "Payroll not found.");
        }

        if (run.Status != PayrollRunStatus.Draft)
        {
            return HrmResult.Fail("payroll.not_draft", "Only a draft payroll can be deleted.");
        }

        await ClearPayslipsAsync(run.Id, ct).ConfigureAwait(false);
        db.Remove(run);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(id);
    }

    private async Task ClearPayslipsAsync(Guid runId, CancellationToken ct)
    {
        var old = await db.Set<Payslip>().Where(p => p.RunId == runId).ToListAsync(ct).ConfigureAwait(false);
        var oldIds = old.Select(p => p.Id).ToList();
        db.RemoveRange(await db.Set<PayslipLine>().Where(l => oldIds.Contains(l.PayslipId)).ToListAsync(ct).ConfigureAwait(false));
        db.RemoveRange(old);
    }

    /// <summary>(Re)builds the run's payslips from the employees' salary setup.</summary>
    private async Task<HrmResult?> CalculateAsync(PayrollRun run, CancellationToken ct)
    {
        var period = run.Period;
        var monthEnd = period.AddMonths(1).AddDays(-1);
        await ClearPayslipsAsync(run.Id, ct).ConfigureAwait(false);

        var employees = await db.Set<Employee>().AsNoTracking()
            .Where(e => !e.IsDeleted && e.HireDate <= monthEnd && (e.LeaveDate == null || e.LeaveDate >= period) && (run.BranchId == null || e.BranchId == run.BranchId))
            .OrderBy(e => e.FullName).ToListAsync(ct).ConfigureAwait(false);
        var ids = employees.Select(e => e.Id).ToList();
        var components = (await db.Set<PayComponent>().AsNoTracking().Where(c => ids.Contains(c.EmployeeId) && (c.Month == null || c.Month == period))
            .ToListAsync(ct).ConfigureAwait(false)).ToLookup(c => c.EmployeeId);
        var loans = (await db.Set<EmployeeLoan>().AsNoTracking().Where(l => ids.Contains(l.EmployeeId) && l.FirstMonth <= period && l.Repaid < l.Principal)
            .ToListAsync(ct).ConfigureAwait(false)).ToLookup(l => l.EmployeeId);
        var settings = await SettingsAsync(ct).ConfigureAwait(false);
        var table = await TableOnAsync(monthEnd, ct).ConfigureAwait(false);

        (run.Gross, run.Net, run.Irps, run.InssEmployee, run.InssEmployer, run.CompanyCovered) = (0, 0, 0, 0, 0, 0);
        foreach (var e in employees)
        {
            var mine = components[e.Id].ToList();
            if (e.BasicSalary == 0 && mine.Count == 0)
            {
                continue; // no salary set up: not on the payroll
            }

            var slip = new Payslip(run.Id, e.Id) { BranchId = e.BranchId, CostCentreId = e.CostCentreId, Dependants = e.Dependants };
            db.Add(slip);
            var loanLines = loans[e.Id].Select(l => (Loan: l, Amount: Math.Min(l.Installment, l.Principal - l.Repaid))).Where(x => x.Amount > 0).ToList();
            var result = PayrollCalculator.Calculate(e.BasicSalary, mine.Select(c => (c.Kind, c.ValueFor(e.BasicSalary))), loanLines.Sum(x => x.Amount),
                e.Dependants, settings, e.InssCompanyPaysAll, table);

            (slip.Basic, slip.Gross, slip.Loans, slip.Deductions, slip.InssEmployee, slip.InssEmployer, slip.Irps, slip.CompanyCovered, slip.Net) =
                (result.Basic, result.Gross, result.Loans, result.Deductions, result.InssEmployee, result.InssEmployer, result.Irps, result.CompanyCovered, result.Net);

            db.Add(new PayslipLine(slip.Id, LineBasic, "Basic salary", result.Basic));
            foreach (var c in mine)
            {
                db.Add(new PayslipLine(slip.Id, (int)c.Kind, c.Name, c.ValueFor(e.BasicSalary)));
            }

            foreach (var (loan, amount) in loanLines)
            {
                db.Add(new PayslipLine(slip.Id, LineLoan, loan.Name, amount) { LoanId = loan.Id });
            }

            db.Add(new PayslipLine(slip.Id, LineInssEmployee, "INSS", result.InssEmployee));
            db.Add(new PayslipLine(slip.Id, LineIrps, "IRPS", result.Irps));
            db.Add(new PayslipLine(slip.Id, LineInssEmployer, "INSS (company)", result.InssEmployer));
            if (result.CompanyCovered != 0)
            {
                db.Add(new PayslipLine(slip.Id, LineCompanyIrps, "IRPS (company)", result.CompanyCovered));
            }

            run.Gross += result.Gross;
            run.Net += result.Net;
            run.Irps += result.Irps;
            run.InssEmployee += result.InssEmployee;
            run.InssEmployer += result.InssEmployer;
            run.CompanyCovered += result.CompanyCovered;
        }

        return null;
    }

    /// <summary>Approves a draft: the accounting module posts the accrual in the same save, and loan instalments count as repaid.</summary>
    public async Task<HrmResult> ApproveAsync(Guid id, CancellationToken ct = default)
    {
        var run = await db.Set<PayrollRun>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (run is null)
        {
            return HrmResult.Fail("payroll.not_found", "Payroll not found.");
        }

        if (run.Status != PayrollRunStatus.Draft)
        {
            return HrmResult.Fail("payroll.not_draft", "This payroll is already approved.");
        }

        if (!await db.Set<Payslip>().AnyAsync(p => p.RunId == id, ct).ConfigureAwait(false))
        {
            return HrmResult.Fail("payroll.empty", "This payroll has no payslips. Set up salaries and recalculate.");
        }

        await ApplyLoansAsync(id, 1, ct).ConfigureAwait(false);
        (run.Status, run.ApprovedBy, run.ApprovedAtUtc) = (PayrollRunStatus.Approved, actor.UserId, clock.UtcNow.UtcDateTime);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(id);
    }

    /// <summary>Back to draft while nothing is paid: the accrual is reversed and the loan instalments given back.</summary>
    public async Task<HrmResult> ReopenAsync(Guid id, CancellationToken ct = default)
    {
        var run = await db.Set<PayrollRun>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (run is null)
        {
            return HrmResult.Fail("payroll.not_found", "Payroll not found.");
        }

        if (run.Status != PayrollRunStatus.Approved || run.IrpsPaid || run.InssPaid || await db.Set<Payslip>().AnyAsync(p => p.RunId == id && p.Paid, ct).ConfigureAwait(false))
        {
            return HrmResult.Fail("payroll.paid", "Only an approved payroll with nothing paid yet can be reopened.");
        }

        await ApplyLoansAsync(id, -1, ct).ConfigureAwait(false);
        (run.Status, run.ApprovedBy, run.ApprovedAtUtc) = (PayrollRunStatus.Draft, null, null);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(id);
    }

    private async Task ApplyLoansAsync(Guid runId, int sign, CancellationToken ct)
    {
        var slipIds = await db.Set<Payslip>().Where(p => p.RunId == runId).Select(p => p.Id).ToListAsync(ct).ConfigureAwait(false);
        var deducted = (await db.Set<PayslipLine>().AsNoTracking().Where(l => slipIds.Contains(l.PayslipId) && l.LoanId != null).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(l => l.LoanId!.Value).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount));
        var ids = deducted.Keys.ToList();
        foreach (var loan in await db.Set<EmployeeLoan>().Where(l => ids.Contains(l.Id)).ToListAsync(ct).ConfigureAwait(false))
        {
            loan.Repaid += sign * deducted[loan.Id];
        }
    }

    /// <summary>Pays net salaries from a money account: one treasury movement per payslip (salaries payable goes down).</summary>
    public async Task<HrmResult> PayAsync(Guid id, PayPayrollRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var run = await db.Set<PayrollRun>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (run is null)
        {
            return HrmResult.Fail("payroll.not_found", "Payroll not found.");
        }

        if (run.Status == PayrollRunStatus.Draft)
        {
            return HrmResult.Fail("payroll.not_approved", "Approve the payroll before paying it.");
        }

        if (r.Date < run.Period)
        {
            return HrmResult.Fail("payroll.date_invalid", "Salaries cannot be paid before the month they are for.");
        }

        var chosen = r.PayslipIds is { Count: > 0 } ? r.PayslipIds : null;
        var slips = await db.Set<Payslip>().Where(p => p.RunId == id && !p.Paid && (chosen == null || chosen.Contains(p.Id))).ToListAsync(ct).ConfigureAwait(false);
        if (slips.Count == 0)
        {
            return HrmResult.Fail("payroll.nothing_to_pay", "There is nothing left to pay on this payroll.");
        }

        var empIds = slips.Select(s => s.EmployeeId).ToList();
        var names = await db.Set<Employee>().AsNoTracking().Where(e => empIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.Code + " " + e.FullName, ct).ConfigureAwait(false);
        foreach (var s in slips)
        {
            s.Paid = true;
            if (s.Net > 0)
            {
                treasury.Post(new MoneyPost(PayslipSource, s.Id, r.Date, null, run.Number,
                    [new MoneyLine(r.AccountId, false, 16, s.Net, null, names.GetValueOrDefault(s.EmployeeId))]));
            }
        }

        if (!await db.Set<Payslip>().AnyAsync(p => p.RunId == id && !p.Paid && !slips.Select(x => x.Id).Contains(p.Id), ct).ConfigureAwait(false))
        {
            run.Status = PayrollRunStatus.Paid;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(id);
    }

    /// <summary>Pays the month's IRPS (withheld + taken on by the company) or INSS (worker + company) to the state.</summary>
    public async Task<HrmResult> PayStatutoryAsync(Guid id, PayStatutoryRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var run = await db.Set<PayrollRun>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (run is null)
        {
            return HrmResult.Fail("payroll.not_found", "Payroll not found.");
        }

        if (run.Status == PayrollRunStatus.Draft)
        {
            return HrmResult.Fail("payroll.not_approved", "Approve the payroll before paying its taxes.");
        }

        var irps = string.Equals(r.Tax, "irps", StringComparison.OrdinalIgnoreCase);
        if (!irps && !string.Equals(r.Tax, "inss", StringComparison.OrdinalIgnoreCase))
        {
            return HrmResult.Fail("payroll.tax_invalid", "Choose IRPS or INSS.");
        }

        if (irps ? run.IrpsPaid : run.InssPaid)
        {
            return HrmResult.Fail("payroll.tax_paid", "This tax is already paid for this payroll.");
        }

        var amount = irps ? run.Irps + run.CompanyCovered : run.InssEmployee + run.InssEmployer;
        if (amount > 0)
        {
            var reference = string.IsNullOrWhiteSpace(r.Reference) ? (irps ? "IRPS " : "INSS ") + run.Period.ToString("MM/yyyy", System.Globalization.CultureInfo.InvariantCulture) : r.Reference.Trim();
            treasury.Post(new MoneyPost(RunSource, run.Id, r.Date, null, run.Number, [new MoneyLine(r.AccountId, false, irps ? 17 : 18, amount, null, reference)]));
        }

        if (irps)
        {
            run.IrpsPaid = true;
        }
        else
        {
            run.InssPaid = true;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(id);
    }

    // ---- monthly tax report -----------------------------------------------------------------

    /// <summary>IRPS and INSS per employee for a month, from approved payrolls (the base of the monthly returns).</summary>
    public async Task<TaxReportDto> TaxReportAsync(int year, int month, CancellationToken ct = default)
    {
        var period = new DateOnly(year, month, 1);
        var runIds = await db.Set<PayrollRun>().AsNoTracking().Where(r => r.Period == period && r.Status != PayrollRunStatus.Draft).Select(r => r.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var slips = await db.Set<Payslip>().AsNoTracking().Where(p => runIds.Contains(p.RunId)).ToListAsync(ct).ConfigureAwait(false);
        var empIds = slips.Select(s => s.EmployeeId).Distinct().ToList();
        var employees = await db.Set<Employee>().AsNoTracking().Where(e => empIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct).ConfigureAwait(false);
        var rows = slips.Select(s =>
            {
                var e = employees.GetValueOrDefault(s.EmployeeId);
                return new TaxReportRow(e?.Code ?? "", e?.FullName ?? "", e?.TaxNumber, e?.SocialSecurityNumber, s.Dependants, s.Gross,
                    Math.Max(0, s.Gross - s.Loans - s.Deductions), s.InssEmployee, s.InssEmployer, s.Irps, s.CompanyCovered);
            })
            .OrderBy(r => r.FullName).ToList();
        return new TaxReportDto(year, month, rows, rows.Sum(r => r.Gross), rows.Sum(r => r.InssEmployee), rows.Sum(r => r.InssEmployer),
            rows.Sum(r => r.Irps), rows.Sum(r => r.CompanyCovered));
    }
}
