namespace ErpPos.Hrm.Domain;

/// <summary>What one employee's pay comes to in a month.</summary>
public sealed record PayResult(
    decimal Basic, decimal Allowances, decimal Commissions, decimal OtherPayments, decimal Overtime, decimal Gross,
    decimal Loans, decimal Deductions, decimal InssEmployee, decimal InssEmployer, decimal Irps, decimal CompanyCovered, decimal Net);

/// <summary>
/// The payroll arithmetic, the same as erp-saas (PaySlipController.recalculatePayslipPayroll + PayrollTaxService):
/// <list type="bullet">
/// <item>gross = basic + allowances + commissions + other payments + overtime;</item>
/// <item>net before statutory = gross − loan instalments − deductions;</item>
/// <item>INSS on the net before statutory: worker 3 %, company 4 % (the company takes on the worker's 3 % too when the
/// burden setting or the employee says so);</item>
/// <item>IRPS on the gross with the employee's dependants, from the table in force (0 withheld when the company pays all —
/// then it is a company cost, kept in <see cref="PayResult.CompanyCovered"/>);</item>
/// <item>net = net before statutory − INSS worker − IRPS withheld.</item>
/// </list>
/// Rounded half away from zero to the cent, like PHP's round().
/// </summary>
public static class PayrollCalculator
{
    public static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    public static PayResult Calculate(
        decimal basic, IEnumerable<(PayComponentKind Kind, decimal Value)> components, decimal loans, int dependants,
        PayrollSettings settings, bool companyPaysEmployeeInss, IReadOnlyList<IrpsTableRow> irpsTable)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var list = components.ToList();
        decimal Sum(PayComponentKind k) => R(list.Where(c => c.Kind == k).Sum(c => c.Value));

        var allowances = Sum(PayComponentKind.Allowance);
        var commissions = Sum(PayComponentKind.Commission);
        var other = Sum(PayComponentKind.OtherPayment);
        var overtime = Sum(PayComponentKind.Overtime);
        var deductions = Sum(PayComponentKind.Deduction);
        var gross = R(basic + allowances + commissions + other + overtime);
        var netBefore = R(gross - loans - deductions);

        var inssBase = Math.Max(0, netBefore);
        var workerShare = R(inssBase * settings.InssEmployeePct / 100);
        var companyShare = R(inssBase * settings.InssEmployerPct / 100);
        decimal inssEmployee, inssEmployer;
        if (companyPaysEmployeeInss || settings.Burden != PayrollBurden.WorkerPays)
        {
            (inssEmployee, inssEmployer) = (0, R(workerShare + companyShare));
        }
        else
        {
            (inssEmployee, inssEmployer) = (workerShare, companyShare);
        }

        var irpsDue = Irps(gross, dependants, irpsTable);
        var (irps, covered) = settings.Burden == PayrollBurden.CompanyPaysAll ? (0m, irpsDue) : (irpsDue, 0m);
        var net = Math.Max(0, R(netBefore - inssEmployee - irps));
        return new PayResult(basic, allowances, commissions, other, overtime, gross, loans, deductions, inssEmployee, inssEmployer, irps, covered, net);
    }

    /// <summary>IRPS to withhold on a monthly gross: the row with the highest lower limit not above it; no base = nothing.</summary>
    public static decimal Irps(decimal gross, int dependants, IReadOnlyList<IrpsTableRow> table)
    {
        ArgumentNullException.ThrowIfNull(table);
        gross = Math.Max(0, gross);
        var row = table.Where(r => r.SalaryFrom <= gross).OrderByDescending(r => r.SalaryFrom).FirstOrDefault();
        if (row?.BaseFor(dependants) is not { } b || row.Coefficient is not { } c)
        {
            return 0;
        }

        return R(Math.Max(0, b + ((gross - row.SalaryFrom) * c)));
    }

    /// <summary>The table in force on a date: the rows of the latest version that started on or before it.</summary>
    public static IReadOnlyList<IrpsTableRow> TableOn(IEnumerable<IrpsTableRow> all, DateOnly date)
    {
        var rows = all.ToList();
        var version = rows.Where(r => r.ValidFrom <= date).Select(r => (DateOnly?)r.ValidFrom).Max();
        return version is { } v ? rows.Where(r => r.ValidFrom == v).ToList() : [];
    }

    /// <summary>The official table (Lei 20/2013, art. 65-A, in force from 1 January 2014); "–" in the table is a null base.</summary>
    public static IReadOnlyList<IrpsTableRow> Table2014()
    {
        var from = new DateOnly(2014, 1, 1);
        IrpsTableRow Row(decimal salaryFrom, decimal? coefficient, decimal? b0, decimal? b1, decimal? b2, decimal? b3, decimal? b4) =>
            new(from, salaryFrom, coefficient) { Base0 = b0, Base1 = b1, Base2 = b2, Base3 = b3, Base4Plus = b4 };

        return
        [
            Row(0, null, null, null, null, null, null),
            Row(20_250, 0.10m, 0, null, null, null, null),
            Row(20_750, 0.10m, 50, 0, null, null, null),
            Row(21_000, 0.10m, 75, 25, 0, null, null),
            Row(21_250, 0.10m, 100, 50, 25, 0, null),
            Row(21_750, 0.10m, 150, 100, 75, 50, 0),
            Row(22_250, 0.15m, 200, 150, 125, 100, 50),
            Row(32_750, 0.20m, 1_775, 1_725, 1_700, 1_675, 1_625),
            Row(60_750, 0.25m, 7_375, 7_325, 7_300, 7_275, 7_225),
            Row(144_750, 0.32m, 28_375, 28_325, 28_300, 28_275, 28_225),
        ];
    }
}
