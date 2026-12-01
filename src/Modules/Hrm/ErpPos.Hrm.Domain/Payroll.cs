using ErpPos.SharedKernel;

namespace ErpPos.Hrm.Domain;

public enum PayComponentKind
{
    Allowance = 0,
    Commission = 1,
    OtherPayment = 2,

    /// <summary>Deduction from pay (erp-saas "saturation deduction"): lowers the net, not the IRPS base.</summary>
    Deduction = 3,

    /// <summary>Overtime: days × hours × rate.</summary>
    Overtime = 4,
}

/// <summary>
/// A standing pay item of an employee (erp-saas allowances, commissions, other payments, deductions, overtime):
/// a fixed amount or a percentage of the basic salary, every month or only in one month.
/// </summary>
public sealed class PayComponent : Entity
{
    private PayComponent()
    {
    }

    public PayComponent(Guid employeeId, PayComponentKind kind, string name)
    {
        EmployeeId = employeeId;
        Kind = kind;
        Name = name;
    }

    public Guid EmployeeId { get; private set; }

    public PayComponentKind Kind { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The amount is a percentage of the basic salary (otherwise a fixed amount).</summary>
    public bool IsPercent { get; set; }

    public decimal Amount { get; set; }

    /// <summary>Overtime only.</summary>
    public decimal Days { get; set; }

    public decimal Hours { get; set; }

    public decimal Rate { get; set; }

    /// <summary>First day of the only month it applies to (null = every month).</summary>
    public DateOnly? Month { get; set; }

    public decimal ValueFor(decimal basic) => Kind == PayComponentKind.Overtime
        ? Math.Round(Days * Hours * Rate, 2)
        : IsPercent ? Math.Round(Amount * basic / 100, 2) : Amount;
}

/// <summary>Money lent to an employee, deducted from pay in monthly instalments until repaid (erp-saas loans).</summary>
public sealed class EmployeeLoan : Entity
{
    private EmployeeLoan()
    {
    }

    public EmployeeLoan(Guid employeeId, string name, decimal principal, decimal installment, DateOnly firstMonth)
    {
        EmployeeId = employeeId;
        Name = name;
        Principal = principal;
        Installment = installment;
        FirstMonth = firstMonth;
    }

    public Guid EmployeeId { get; private set; }

    public string Name { get; set; } = string.Empty;

    public decimal Principal { get; set; }

    public decimal Installment { get; set; }

    /// <summary>First payroll month deducted (first day of the month).</summary>
    public DateOnly FirstMonth { get; set; }

    /// <summary>Deducted so far by approved payrolls.</summary>
    public decimal Repaid { get; set; }

    public decimal Outstanding => Principal - Repaid;
}

/// <summary>
/// One line of the IRPS withholding table (Lei 20/2013, art. 65-A): from this gross salary, the base to withhold
/// per number of dependants plus a coefficient on each unit above the lower limit. Null base = nothing withheld.
/// Kept as data with the date it applies from, so a new table is added, never typed over the old one.
/// </summary>
public sealed class IrpsTableRow : Entity
{
    private IrpsTableRow()
    {
    }

    public IrpsTableRow(DateOnly validFrom, decimal salaryFrom, decimal? coefficient)
    {
        ValidFrom = validFrom;
        SalaryFrom = salaryFrom;
        Coefficient = coefficient;
    }

    public DateOnly ValidFrom { get; private set; }

    public decimal SalaryFrom { get; private set; }

    public decimal? Base0 { get; set; }

    public decimal? Base1 { get; set; }

    public decimal? Base2 { get; set; }

    public decimal? Base3 { get; set; }

    public decimal? Base4Plus { get; set; }

    public decimal? Coefficient { get; private set; }

    public decimal? BaseFor(int dependants) => dependants switch
    {
        <= 0 => Base0,
        1 => Base1,
        2 => Base2,
        3 => Base3,
        _ => Base4Plus,
    };
}

public enum PayrollBurden
{
    /// <summary>The worker pays INSS 3 % and IRPS from their pay.</summary>
    WorkerPays = 0,

    /// <summary>The company also pays the worker's INSS share.</summary>
    CompanyPaysInss = 1,

    /// <summary>The company pays INSS and IRPS: nothing statutory is taken from the pay.</summary>
    CompanyPaysAll = 2,
}

/// <summary>Company payroll settings (one row).</summary>
public sealed class PayrollSettings : Entity
{
    public PayrollBurden Burden { get; set; }

    public decimal InssEmployeePct { get; set; } = 3;

    public decimal InssEmployerPct { get; set; } = 4;
}

public enum PayrollRunStatus
{
    Draft = 0,

    /// <summary>Approved: the accrual journal is posted and loan instalments are counted.</summary>
    Approved = 1,
    Paid = 2,
}

/// <summary>One month's payroll (erp-saas "generate payslips"): calculated, reviewed, approved (accrued), then paid.</summary>
public sealed class PayrollRun : Entity
{
    private PayrollRun()
    {
    }

    public PayrollRun(DateOnly period, Guid? branchId)
    {
        Period = period;
        BranchId = branchId;
    }

    /// <summary>Only this branch's employees (null = the whole company).</summary>
    public Guid? BranchId { get; private set; }

    public string Number { get; set; } = string.Empty;

    /// <summary>First day of the month paid.</summary>
    public DateOnly Period { get; private set; }

    public PayrollRunStatus Status { get; set; }

    public decimal Gross { get; set; }

    public decimal Net { get; set; }

    public decimal Irps { get; set; }

    public decimal InssEmployee { get; set; }

    public decimal InssEmployer { get; set; }

    /// <summary>IRPS the company pays instead of the worker (burden "company pays all"): a company cost, not withheld.</summary>
    public decimal CompanyCovered { get; set; }

    public Guid? ApprovedBy { get; set; }

    public DateTime? ApprovedAtUtc { get; set; }

    public bool IrpsPaid { get; set; }

    public bool InssPaid { get; set; }
}

/// <summary>An employee's payslip in a run; its components are <see cref="PayslipLine"/> rows.</summary>
public sealed class Payslip : Entity
{
    private Payslip()
    {
    }

    public Payslip(Guid runId, Guid employeeId)
    {
        RunId = runId;
        EmployeeId = employeeId;
    }

    public Guid RunId { get; private set; }

    public Guid EmployeeId { get; private set; }

    public Guid BranchId { get; set; }

    public Guid? CostCentreId { get; set; }

    public int Dependants { get; set; }

    public decimal Basic { get; set; }

    /// <summary>Basic + allowances + commissions + other payments + overtime (the IRPS base).</summary>
    public decimal Gross { get; set; }

    public decimal Loans { get; set; }

    public decimal Deductions { get; set; }

    public decimal Irps { get; set; }

    public decimal InssEmployee { get; set; }

    public decimal InssEmployer { get; set; }

    /// <summary>IRPS the company pays instead of the worker (burden "company pays all"): a company cost, not withheld.</summary>
    public decimal CompanyCovered { get; set; }

    public decimal Net { get; set; }

    public bool Paid { get; set; }
}

public sealed class PayslipLine : Entity
{
    private PayslipLine()
    {
    }

    public PayslipLine(Guid payslipId, int kind, string name, decimal amount)
    {
        PayslipId = payslipId;
        Kind = kind;
        Name = name;
        Amount = amount;
    }

    public Guid PayslipId { get; private set; }

    /// <summary>0–4 the <see cref="PayComponentKind"/>s, 10 basic, 11 loan, 12 IRPS, 13 INSS employee, 14 INSS employer (company cost).</summary>
    public int Kind { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public decimal Amount { get; private set; }

    public Guid? LoanId { get; set; }
}
