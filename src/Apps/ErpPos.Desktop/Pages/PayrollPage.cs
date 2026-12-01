using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Accounting.Contracts;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Hrm.Contracts;
using ErpPos.Identity.Contracts;
using ErpPos.Settings.Contracts;
using ErpPos.Treasury.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Payroll (erp-saas Payroll: set salary, payslips, payroll tax): monthly runs calculated like erp-saas (IRPS table,
/// INSS 3 % / 4 %, burden modes), approval (posts the accrual), payment of salaries and of IRPS / INSS, prints and the tax report.
/// </summary>
public sealed partial class PayrollViewModel(IdentityApi api) : ObservableObject, IPageActivated, INavTarget
{
    private static LocalizationManager T => LocalizationManager.Instance;

    public ObservableCollection<RunRow> Runs { get; } = [];

    public ObservableCollection<PayslipDto> Payslips { get; } = [];

    public ObservableCollection<EmployeeLookup> Employees { get; } = [];

    public ObservableCollection<ComponentRow> Components { get; } = [];

    public ObservableCollection<LoanRow> Loans { get; } = [];

    public ObservableCollection<OptionItem> Accounts { get; } = [];

    public ObservableCollection<OptionItem> CostCentres { get; } = [];

    public ObservableCollection<TaxReportRow> TaxRows { get; } = [];

    public ObservableCollection<IrpsRowDto> IrpsTable { get; } = [];

    public IReadOnlyList<OptionItem> Kinds { get; } =
    [
        new(null, "PayKind_0", 0), new(null, "PayKind_1", 1), new(null, "PayKind_2", 2), new(null, "PayKind_3", 3), new(null, "PayKind_4", 4),
    ];

    public IReadOnlyList<OptionItem> Burdens { get; } = [new(null, "PayBurden_0", 0), new(null, "PayBurden_1", 1), new(null, "PayBurden_2", 2)];

    public bool CanManage => api.PermissionLevel(PayrollPermissions.Manage) != PermissionMode.None;

    public bool CanApprove => api.PermissionLevel(PayrollPermissions.Approve) != PermissionMode.None;

    [ObservableProperty]
    public partial int TabIndex { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated()
    {
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(CanApprove));
        LoadCommand.Execute(null);
    }

    public void Go(int tab) => TabIndex = tab;

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            if (Employees.Count == 0)
            {
                Employees.ReplaceAll(await api.GetAsync<List<EmployeeLookup>>(HrmApi.Lookup).ConfigureAwait(true) ?? []);
                Accounts.ReplaceAll((await api.GetAsync<List<MoneyAccountDto>>(TreasuryApi.Accounts).ConfigureAwait(true) ?? []).Where(a => a.Kind != 3)
                    .Select(a => new OptionItem(a.Id, a.Name)));
                PayAccount ??= Accounts.FirstOrDefault();
                CostCentres.ReplaceAll([OptionItem.None(), .. (await api.GetAsync<List<CostCentreDto>>(CostCentreApi.Centres).ConfigureAwait(true) ?? [])
                    .Where(c => c.IsActive).Select(c => new OptionItem(c.Id, $"{c.Code} {c.Name}"))]);
            }

            await LoadRunsAsync().ConfigureAwait(true);
            var s = await api.GetAsync<PayrollSettingsDto>(PayrollApi.Settings).ConfigureAwait(true);
            if (s is not null)
            {
                (Burden, InssEmployeePct, InssEmployerPct) = (Burdens.FirstOrDefault(b => b.Value == s.Burden) ?? Burdens[0], (double)s.InssEmployeePct, (double)s.InssEmployerPct);
            }

            IrpsTable.ReplaceAll(await api.GetAsync<List<IrpsRowDto>>(PayrollApi.IrpsTable).ConfigureAwait(true) ?? []);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    // ---- runs -------------------------------------------------------------------------------

    [ObservableProperty]
    public partial RunRow? SelectedRun { get; set; }

    [ObservableProperty]
    public partial PayslipDto? SelectedPayslip { get; set; }

    [ObservableProperty]
    public partial DateTime RunMonth { get; set; } = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    [ObservableProperty]
    public partial OptionItem? PayAccount { get; set; }

    [ObservableProperty]
    public partial DateTime PayDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? RunSummary { get; set; }

    public bool RunIsDraft => SelectedRun?.Run.Status == 0;

    public bool RunIsApproved => SelectedRun?.Run.Status is 1 or 2;

    private async Task LoadRunsAsync()
    {
        var keep = SelectedRun?.Run.Id;
        Runs.ReplaceAll((await api.GetAsync<List<PayrollRunDto>>(PayrollApi.Runs).ConfigureAwait(true) ?? []).Select(Row));
        SelectedRun = Runs.FirstOrDefault(r => r.Run.Id == keep) ?? Runs.FirstOrDefault();
    }

    private static RunRow Row(PayrollRunDto r) => new(r, r.Period.ToString("MMMM yyyy", T.Culture), T["PayStatus_" + r.Status.ToString(CultureInfo.InvariantCulture)]);

    partial void OnSelectedRunChanged(RunRow? value)
    {
        OnPropertyChanged(nameof(RunIsDraft));
        OnPropertyChanged(nameof(RunIsApproved));
        _ = OpenRunAsync(value?.Run.Id);
    }

    private async Task OpenRunAsync(Guid? id)
    {
        if (id is null)
        {
            Payslips.Clear();
            RunSummary = null;
            return;
        }

        try
        {
            var d = await api.GetAsync<PayrollRunDetailDto>(PayrollApi.Run(id.Value)).ConfigureAwait(true);
            Payslips.ReplaceAll(d?.Payslips ?? []);
            if (d is not null)
            {
                var r = d.Run;
                RunSummary = string.Format(T.Culture, T["Pay_Summary"], r.Employees, PosViewModel.Money(r.Gross), PosViewModel.Money(r.InssEmployee + r.InssEmployer),
                    PosViewModel.Money(r.Irps + r.CompanyCovered), PosViewModel.Money(r.Net), PosViewModel.Money(r.Paid))
                    + (r.IrpsPaid ? "  ·  " + T["Pay_IrpsPaid"] : "") + (r.InssPaid ? "  ·  " + T["Pay_InssPaid"] : "");
            }
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task GenerateAsync()
    {
        var r = await SendAsync(HttpMethod.Post, PayrollApi.Runs, new CreatePayrollRunRequest(DateOnly.FromDateTime(RunMonth), null)).ConfigureAwait(true);
        if (r is { Success: true, Id: { } id })
        {
            await LoadRunsAsync().ConfigureAwait(true);
            SelectedRun = Runs.FirstOrDefault(x => x.Run.Id == id);
        }
    }

    [RelayCommand]
    private Task RecalculateAsync() => RunActionAsync(PayrollApi.Recalculate);

    [RelayCommand]
    private Task ApproveAsync() => RunActionAsync(PayrollApi.Approve);

    [RelayCommand]
    private Task ReopenAsync() => RunActionAsync(PayrollApi.Reopen);

    [RelayCommand]
    private async Task DeleteRunAsync()
    {
        if (SelectedRun is { } run && await SendAsync(HttpMethod.Delete, PayrollApi.Delete(run.Run.Id), null).ConfigureAwait(true) is { Success: true })
        {
            SelectedRun = null;
            await LoadRunsAsync().ConfigureAwait(true);
        }
    }

    private async Task RunActionAsync(Func<Guid, string> route)
    {
        if (SelectedRun is { } run && await SendAsync(HttpMethod.Post, route(run.Run.Id), new { }).ConfigureAwait(true) is { Success: true })
        {
            await LoadRunsAsync().ConfigureAwait(true);
            await OpenRunAsync(run.Run.Id).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task PaySalariesAsync()
    {
        if (SelectedRun is not { } run || PayAccount?.Id is not { } account)
        {
            Show(T["Pay_ChooseAccount"], error: true);
            return;
        }

        if (await SendAsync(HttpMethod.Post, PayrollApi.Pay(run.Run.Id), new PayPayrollRequest(account, DateOnly.FromDateTime(PayDate), null)).ConfigureAwait(true) is { Success: true })
        {
            await LoadRunsAsync().ConfigureAwait(true);
            await OpenRunAsync(run.Run.Id).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private Task PayIrpsAsync() => PayTaxAsync("irps");

    [RelayCommand]
    private Task PayInssAsync() => PayTaxAsync("inss");

    private async Task PayTaxAsync(string tax)
    {
        if (SelectedRun is not { } run || PayAccount?.Id is not { } account)
        {
            Show(T["Pay_ChooseAccount"], error: true);
            return;
        }

        if (await SendAsync(HttpMethod.Post, PayrollApi.PayStatutory(run.Run.Id), new PayStatutoryRequest(tax, account, DateOnly.FromDateTime(PayDate), null))
                .ConfigureAwait(true) is { Success: true })
        {
            await LoadRunsAsync().ConfigureAwait(true);
            await OpenRunAsync(run.Run.Id).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task PrintRunAsync()
    {
        if (SelectedRun is { } run)
        {
            await Printing.DocumentPreview.ShowAsync(api, PayrollApi.RunPrint(run.Run.Id), "Pay_Title", PrintSlots.Hr).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task PrintPayslipAsync()
    {
        if (SelectedPayslip is { } slip)
        {
            await Printing.DocumentPreview.ShowAsync(api, PayrollApi.PayslipPrint(slip.Id), "Pay_Payslip", PrintSlots.Hr).ConfigureAwait(true);
        }
    }

    // ---- salary setup -----------------------------------------------------------------------

    [ObservableProperty]
    public partial EmployeeLookup? SalaryEmployee { get; set; }

    [ObservableProperty]
    public partial double BasicSalary { get; set; }

    [ObservableProperty]
    public partial OptionItem? SalaryCostCentre { get; set; }

    [ObservableProperty]
    public partial bool InssCompanyPaysAll { get; set; }

    [ObservableProperty]
    public partial string? SalaryInfo { get; set; }

    partial void OnSalaryEmployeeChanged(EmployeeLookup? value) => _ = OpenSalaryAsync(value?.Id);

    private async Task OpenSalaryAsync(Guid? id)
    {
        Components.Clear();
        Loans.Clear();
        if (id is null)
        {
            return;
        }

        try
        {
            var s = await api.GetAsync<SalarySetupDto>(PayrollApi.Salary(id.Value)).ConfigureAwait(true);
            if (s is null)
            {
                return;
            }

            (BasicSalary, InssCompanyPaysAll) = ((double)s.BasicSalary, s.InssCompanyPaysAll);
            SalaryCostCentre = CostCentres.FirstOrDefault(c => c.Id == s.CostCentreId) ?? CostCentres.FirstOrDefault();
            SalaryInfo = string.Format(T.Culture, T["Pay_Dependants"], s.Dependants);
            Components.ReplaceAll(s.Components.Select(c => new ComponentRow
            {
                Id = c.Id, Kind = Kinds.FirstOrDefault(k => k.Value == c.Kind) ?? Kinds[0], Name = c.Name, IsPercent = c.IsPercent, Amount = (double)c.Amount,
                Days = (double)c.Days, Hours = (double)c.Hours, Rate = (double)c.Rate, Month = c.Month?.ToDateTime(TimeOnly.MinValue),
            }));
            Loans.ReplaceAll(s.Loans.Select(l => new LoanRow
            {
                Id = l.Id, Name = l.Name, Principal = (double)l.Principal, Installment = (double)l.Installment, FirstMonth = l.FirstMonth.ToDateTime(TimeOnly.MinValue), Repaid = l.Repaid,
            }));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void AddComponent() => Components.Add(new ComponentRow { Kind = Kinds[0] });

    [RelayCommand]
    private void RemoveComponent(ComponentRow? row)
    {
        if (row is not null)
        {
            Components.Remove(row);
        }
    }

    [RelayCommand]
    private void AddLoan() => Loans.Add(new LoanRow { FirstMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1) });

    [RelayCommand]
    private void RemoveLoan(LoanRow? row)
    {
        if (row is not null)
        {
            Loans.Remove(row);
        }
    }

    [RelayCommand]
    private async Task SaveSalaryAsync()
    {
        if (SalaryEmployee is not { } e)
        {
            Show(T["Pay_ChooseEmployee"], error: true);
            return;
        }

        var request = new SaveSalarySetupRequest((decimal)BasicSalary, SalaryCostCentre?.Id, InssCompanyPaysAll,
            Components.Where(c => !string.IsNullOrWhiteSpace(c.Name)).Select(c => new PayComponentDto(c.Id, c.Kind?.Value ?? 0, c.Name!.Trim(), c.IsPercent, (decimal)c.Amount,
                (decimal)c.Days, (decimal)c.Hours, (decimal)c.Rate, c.Month is { } m ? DateOnly.FromDateTime(m) : null)).ToList(),
            Loans.Where(l => !string.IsNullOrWhiteSpace(l.Name)).Select(l => new LoanDto(l.Id, l.Name!.Trim(), (decimal)l.Principal, (decimal)l.Installment,
                DateOnly.FromDateTime(l.FirstMonth), l.Repaid)).ToList());
        if (await SendAsync(HttpMethod.Put, PayrollApi.Salary(e.Id), request).ConfigureAwait(true) is { Success: true })
        {
            await OpenSalaryAsync(e.Id).ConfigureAwait(true);
        }
    }

    // ---- tax report & settings --------------------------------------------------------------

    [ObservableProperty]
    public partial DateTime TaxMonth { get; set; } = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);

    [ObservableProperty]
    public partial string? TaxTotals { get; set; }

    [RelayCommand]
    private async Task LoadTaxAsync()
    {
        try
        {
            var r = await api.GetAsync<TaxReportDto>($"{PayrollApi.TaxReport}?year={TaxMonth.Year}&month={TaxMonth.Month}").ConfigureAwait(true);
            TaxRows.ReplaceAll(r?.Rows ?? []);
            TaxTotals = r is null ? null : string.Format(T.Culture, T["Pay_TaxTotals"], PosViewModel.Money(r.Gross), PosViewModel.Money(r.Irps + r.CompanyCovered),
                PosViewModel.Money(r.InssEmployee + r.InssEmployer));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task PrintTaxAsync() =>
        await Printing.DocumentPreview.ShowAsync(api, $"{PayrollApi.TaxReportPrint}?year={TaxMonth.Year}&month={TaxMonth.Month}", "Pay_TabTax", PrintSlots.Hr).ConfigureAwait(true);

    [ObservableProperty]
    public partial OptionItem? Burden { get; set; }

    [ObservableProperty]
    public partial double InssEmployeePct { get; set; } = 3;

    [ObservableProperty]
    public partial double InssEmployerPct { get; set; } = 4;

    [RelayCommand]
    private async Task SaveSettingsAsync() =>
        await SendAsync(HttpMethod.Put, PayrollApi.Settings, new PayrollSettingsDto(Burden?.Value ?? 0, (decimal)InssEmployeePct, (decimal)InssEmployerPct)).ConfigureAwait(true);

    private async Task<HrmResult?> SendAsync(HttpMethod method, string route, object? body)
    {
        try
        {
            var r = await api.SendJsonAsync<HrmResult>(method, route, body ?? new { }).ConfigureAwait(true);
            Show(r is { Success: true } ? T["Users_Saved"] : r?.ErrorMessage ?? T["Common_Error"], r is not { Success: true });
            return r;
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
            return null;
        }
    }

    private void Show(string text, bool error) => (Message, MessageIsError) = (text, error);
}

public sealed record RunRow(PayrollRunDto Run, string Month, string Status);

public sealed partial class ComponentRow : ObservableObject
{
    public Guid? Id { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOvertime), nameof(IsAmount))]
    public partial OptionItem? Kind { get; set; }

    public bool IsOvertime => Kind?.Value == 4;

    public bool IsAmount => !IsOvertime;

    [ObservableProperty]
    public partial string? Name { get; set; }

    [ObservableProperty]
    public partial bool IsPercent { get; set; }

    [ObservableProperty]
    public partial double Amount { get; set; }

    [ObservableProperty]
    public partial double Days { get; set; }

    [ObservableProperty]
    public partial double Hours { get; set; }

    [ObservableProperty]
    public partial double Rate { get; set; }

    [ObservableProperty]
    public partial DateTime? Month { get; set; }
}

public sealed partial class LoanRow : ObservableObject
{
    public Guid? Id { get; init; }

    public decimal Repaid { get; init; }

    [ObservableProperty]
    public partial string? Name { get; set; }

    [ObservableProperty]
    public partial double Principal { get; set; }

    [ObservableProperty]
    public partial double Installment { get; set; }

    [ObservableProperty]
    public partial DateTime FirstMonth { get; set; }
}

public partial class PayrollView
{
    public PayrollView() => InitializeComponent();
}
