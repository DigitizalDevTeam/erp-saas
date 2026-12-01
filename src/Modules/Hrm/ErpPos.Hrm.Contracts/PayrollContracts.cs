namespace ErpPos.Hrm.Contracts;

public static class PayrollApi
{
    /// <summary>GET / PUT <see cref="PayrollSettingsDto"/>.</summary>
    public const string Settings = "/api/v1/hrm/payroll/settings";

    /// <summary>GET the IRPS table in force (?on=date).</summary>
    public const string IrpsTable = "/api/v1/hrm/payroll/irps-table";

    /// <summary>GET <see cref="SalarySetupDto"/> ; PUT <see cref="SaveSalarySetupRequest"/>: an employee's salary, components and loans.</summary>
    public static string Salary(Guid employeeId) => $"/api/v1/hrm/payroll/salary/{employeeId}";

    /// <summary>GET runs ; POST <see cref="CreatePayrollRunRequest"/>: calculates a month.</summary>
    public const string Runs = "/api/v1/hrm/payroll/runs";

    /// <summary>GET one run with its payslips.</summary>
    public static string Run(Guid id) => $"{Runs}/{id}";

    /// <summary>POST: recalculate a draft run from current salary setups.</summary>
    public static string Recalculate(Guid id) => $"{Runs}/{id}/recalculate";

    /// <summary>POST: approve (posts the accrual journal, counts loan instalments).</summary>
    public static string Approve(Guid id) => $"{Runs}/{id}/approve";

    /// <summary>POST: back to draft (reverses the accrual) while nothing is paid.</summary>
    public static string Reopen(Guid id) => $"{Runs}/{id}/reopen";

    /// <summary>POST <see cref="PayPayrollRequest"/>: pay net salaries (all unpaid or chosen payslips).</summary>
    public static string Pay(Guid id) => $"{Runs}/{id}/pay";

    /// <summary>POST <see cref="PayStatutoryRequest"/>: pay the month's IRPS or INSS to the state.</summary>
    public static string PayStatutory(Guid id) => $"{Runs}/{id}/pay-statutory";

    /// <summary>DELETE: a draft run.</summary>
    public static string Delete(Guid id) => $"{Runs}/{id}";

    /// <summary>GET a payslip as a printable document.</summary>
    public static string PayslipPrint(Guid payslipId) => $"/api/v1/hrm/payroll/payslips/{payslipId}/print";

    /// <summary>GET all payslips of a run as one printable document.</summary>
    public static string RunPrint(Guid id) => $"{Runs}/{id}/print";

    /// <summary>GET the monthly IRPS / INSS report (?year=&amp;month=).</summary>
    public const string TaxReport = "/api/v1/hrm/payroll/tax-report";

    /// <summary>GET the tax report as a printable document (?year=&amp;month=).</summary>
    public const string TaxReportPrint = "/api/v1/hrm/payroll/tax-report/print";
}

public static class PayrollPermissions
{
    public const string View = "hrm.payroll.view";
    public const string Manage = "hrm.payroll.manage";

    /// <summary>Approve, reopen and pay runs.</summary>
    public const string Approve = "hrm.payroll.approve";
}

/// <param name="Burden">0 worker pays, 1 company pays INSS, 2 company pays all.</param>
public sealed record PayrollSettingsDto(int Burden, decimal InssEmployeePct, decimal InssEmployerPct);

public sealed record IrpsRowDto(DateOnly ValidFrom, decimal SalaryFrom, decimal? Base0, decimal? Base1, decimal? Base2, decimal? Base3, decimal? Base4Plus, decimal? Coefficient);

/// <param name="Kind">0 allowance, 1 commission, 2 other payment, 3 deduction, 4 overtime.</param>
public sealed record PayComponentDto(Guid? Id, int Kind, string Name, bool IsPercent, decimal Amount, decimal Days, decimal Hours, decimal Rate, DateOnly? Month);

public sealed record LoanDto(Guid? Id, string Name, decimal Principal, decimal Installment, DateOnly FirstMonth, decimal Repaid);

public sealed record SalarySetupDto(Guid EmployeeId, string Code, string FullName, decimal BasicSalary, Guid? CostCentreId, bool InssCompanyPaysAll,
    int Dependants, IReadOnlyList<PayComponentDto> Components, IReadOnlyList<LoanDto> Loans);

public sealed record SaveSalarySetupRequest(decimal BasicSalary, Guid? CostCentreId, bool InssCompanyPaysAll,
    IReadOnlyList<PayComponentDto> Components, IReadOnlyList<LoanDto> Loans);

/// <param name="Period">Any day of the month; the run is for that month.</param>
/// <param name="BranchId">Only this branch's employees (null = all).</param>
public sealed record CreatePayrollRunRequest(DateOnly Period, Guid? BranchId);

/// <param name="Status">0 draft, 1 approved, 2 paid.</param>
public sealed record PayrollRunDto(Guid Id, DateOnly Period, int Status, int Employees, decimal Gross, decimal InssEmployee, decimal InssEmployer,
    decimal Irps, decimal CompanyCovered, decimal Net, decimal Paid, bool IrpsPaid, bool InssPaid, DateTime? ApprovedAtUtc);

public sealed record PayslipLineDto(int Kind, string Name, decimal Amount);

public sealed record PayslipDto(Guid Id, Guid EmployeeId, string Code, string FullName, Guid BranchId, int Dependants, decimal Basic, decimal Gross,
    decimal Loans, decimal Deductions, decimal InssEmployee, decimal InssEmployer, decimal Irps, decimal CompanyCovered, decimal Net, bool Paid,
    IReadOnlyList<PayslipLineDto> Lines);

public sealed record PayrollRunDetailDto(PayrollRunDto Run, IReadOnlyList<PayslipDto> Payslips);

/// <param name="AccountId">Treasury money account the salaries leave from.</param>
/// <param name="PayslipIds">Empty = every unpaid payslip.</param>
public sealed record PayPayrollRequest(Guid AccountId, DateOnly Date, IReadOnlyList<Guid>? PayslipIds);

/// <param name="Tax">"irps" or "inss".</param>
public sealed record PayStatutoryRequest(string Tax, Guid AccountId, DateOnly Date, string? Reference);

public sealed record TaxReportRow(string Code, string FullName, string? TaxNumber, string? SocialSecurityNumber, int Dependants, decimal Gross,
    decimal InssBase, decimal InssEmployee, decimal InssEmployer, decimal Irps, decimal CompanyCovered);

public sealed record TaxReportDto(int Year, int Month, IReadOnlyList<TaxReportRow> Rows, decimal Gross, decimal InssEmployee, decimal InssEmployer,
    decimal Irps, decimal CompanyCovered);
