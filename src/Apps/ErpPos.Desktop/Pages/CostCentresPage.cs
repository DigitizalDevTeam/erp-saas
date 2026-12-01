using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Accounting.Contracts;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Cost centres (erp-saas Cost Centres): the centres (a branch's centre gets its income and expenses on its own),
/// yearly budgets with approval, allocation templates run each month, and the result per centre.
/// </summary>
public sealed partial class CostCentresViewModel(IdentityApi api) : ObservableObject, IPageActivated, INavTarget
{
    private static LocalizationManager T => LocalizationManager.Instance;

    public ObservableCollection<CostCentreDto> Centres { get; } = [];

    public ObservableCollection<OptionItem> CentreOptions { get; } = [];

    public ObservableCollection<OptionItem> Branches { get; } = [];

    public ObservableCollection<OptionItem> PlAccounts { get; } = [];

    public ObservableCollection<BudgetRow> BudgetLines { get; } = [];

    public ObservableCollection<AllocationTemplateDto> Templates { get; } = [];

    public ObservableCollection<TargetRow> Targets { get; } = [];

    public ObservableCollection<CostCentreReportRowDto> Report { get; } = [];

    public bool CanManage => api.PermissionLevel(AccountingPermissions.Manage) != PermissionMode.None;

    public bool CanApprove => api.PermissionLevel(CostCentrePermissions.ApproveBudget) != PermissionMode.None;

    [ObservableProperty]
    public partial int TabIndex { get; set; }

    // ---- centre form ----
    private Guid? _centreId;

    [ObservableProperty]
    public partial CostCentreDto? SelectedCentre { get; set; }

    [ObservableProperty]
    public partial string? CcCode { get; set; }

    [ObservableProperty]
    public partial string? CcName { get; set; }

    [ObservableProperty]
    public partial OptionItem? CcBranch { get; set; }

    [ObservableProperty]
    public partial bool CcActive { get; set; } = true;

    // ---- budget ----
    [ObservableProperty]
    public partial OptionItem? BudgetCentre { get; set; }

    [ObservableProperty]
    public partial double BudgetYear { get; set; } = DateTime.Today.Year;

    [ObservableProperty]
    public partial string? BudgetStatus { get; set; }

    [ObservableProperty]
    public partial OptionItem? NewBudgetAccount { get; set; }

    [ObservableProperty]
    public partial string? DecisionNote { get; set; }

    // ---- allocation ----
    private Guid? _templateId;

    [ObservableProperty]
    public partial AllocationTemplateDto? SelectedTemplate { get; set; }

    [ObservableProperty]
    public partial string? TplName { get; set; }

    [ObservableProperty]
    public partial OptionItem? TplAccount { get; set; }

    [ObservableProperty]
    public partial OptionItem? TplSource { get; set; }

    [ObservableProperty]
    public partial DateTime RunMonth { get; set; } = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    // ---- report ----
    [ObservableProperty]
    public partial DateTime ReportFrom { get; set; } = new(DateTime.Today.Year, 1, 1);

    [ObservableProperty]
    public partial DateTime ReportTo { get; set; } = DateTime.Today;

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

    partial void OnSelectedCentreChanged(CostCentreDto? value)
    {
        if (value is not null)
        {
            (_centreId, CcCode, CcName, CcActive) = (value.Id, value.Code, value.Name, value.IsActive);
            CcBranch = Branches.FirstOrDefault(b => b.Id == value.BranchId) ?? Branches.FirstOrDefault();
        }
    }

    partial void OnBudgetCentreChanged(OptionItem? value) => LoadBudgetCommand.Execute(null);

    partial void OnSelectedTemplateChanged(AllocationTemplateDto? value)
    {
        if (value is null)
        {
            return;
        }

        (_templateId, TplName) = (value.Id, value.Name);
        TplAccount = PlAccounts.FirstOrDefault(a => a.Id == value.AccountId);
        TplSource = CentreOptions.FirstOrDefault(c => c.Id == value.SourceCostCentreId) ?? CentreOptions.FirstOrDefault();
        Targets.ReplaceAll(value.Targets.Select(t => new TargetRow { Centre = CentreOptions.FirstOrDefault(c => c.Id == t.CostCentreId), Percent = (double)t.Percent }));
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            if (PlAccounts.Count == 0)
            {
                PlAccounts.ReplaceAll((await api.GetAsync<List<LedgerAccountDto>>(AccountingApi.Accounts).ConfigureAwait(true) ?? [])
                    .Where(a => a.IsPostable && a.IsActive && a.Class is 3 or 4).OrderBy(a => a.Code, StringComparer.Ordinal)
                    .Select(a => new OptionItem(a.Id, $"{a.Code} {a.Name}")));
                Branches.ReplaceAll([OptionItem.None(), .. (await api.GetAsync<List<BranchSummary>>(SettingsRoutes.Branches).ConfigureAwait(true) ?? [])
                    .Select(b => new OptionItem(b.Id, b.Name))]);
            }

            var centres = await api.GetAsync<List<CostCentreDto>>(CostCentreApi.Centres).ConfigureAwait(true) ?? [];
            Centres.ReplaceAll(centres);
            CentreOptions.ReplaceAll([OptionItem.None(), .. centres.Where(c => c.IsActive).Select(c => new OptionItem(c.Id, $"{c.Code} {c.Name}"))]);
            BudgetCentre ??= CentreOptions.Skip(1).FirstOrDefault();
            Templates.ReplaceAll(await api.GetAsync<List<AllocationTemplateDto>>(CostCentreApi.Templates).ConfigureAwait(true) ?? []);
            Report.ReplaceAll(await api.GetAsync<List<CostCentreReportRowDto>>($"{CostCentreApi.Report}?from={ReportFrom:yyyy-MM-dd}&to={ReportTo:yyyy-MM-dd}")
                .ConfigureAwait(true) ?? []);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void NewCentre() => (_centreId, SelectedCentre, CcCode, CcName, CcBranch, CcActive) = (null, null, null, null, Branches.FirstOrDefault(), true);

    [RelayCommand]
    private async Task SaveCentreAsync()
    {
        var body = new SaveCostCentreRequest(CcCode ?? string.Empty, CcName ?? string.Empty, null, CcBranch?.Id, null, CcActive);
        if (await SendAsync(_centreId is null ? HttpMethod.Post : HttpMethod.Put, _centreId is { } id ? CostCentreApi.Centre(id) : CostCentreApi.Centres, body).ConfigureAwait(true)
            is { Success: true })
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    // ---- budget ----

    [RelayCommand]
    private async Task LoadBudgetAsync()
    {
        if (BudgetCentre?.Id is not { } id)
        {
            BudgetLines.Clear();
            return;
        }

        try
        {
            var b = await api.GetAsync<CostBudgetDto>($"{CostCentreApi.Budget(id)}?year={(int)BudgetYear}").ConfigureAwait(true);
            BudgetLines.ReplaceAll((b?.Lines ?? []).Select(l => new BudgetRow(l.AccountId, l.Account, l.Months, l.ActualTotal)));
            BudgetStatus = b is null ? null : T["CcBudget_" + b.Status.ToString(CultureInfo.InvariantCulture)] + (b.Note is { } n ? $" — {n}" : string.Empty);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void AddBudgetLine()
    {
        if (NewBudgetAccount is { Id: { } id } a && BudgetLines.All(l => l.AccountId != id))
        {
            BudgetLines.Add(new BudgetRow(id, a.Text, Enumerable.Repeat(0m, 12).ToList(), 0));
        }
    }

    [RelayCommand]
    private async Task SaveBudgetAsync()
    {
        if (BudgetCentre?.Id is not { } id)
        {
            return;
        }

        var body = new SaveCostBudgetRequest((int)BudgetYear, BudgetLines.Select(l => new CostBudgetLineInput(l.AccountId, l.MonthValues())).ToList());
        if (await SendAsync(HttpMethod.Put, CostCentreApi.Budget(id), body).ConfigureAwait(true) is { Success: true })
        {
            await LoadBudgetAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task SubmitBudgetAsync()
    {
        if (BudgetCentre?.Id is { } id && await SendAsync(HttpMethod.Post, $"{CostCentreApi.SubmitBudget(id)}?year={(int)BudgetYear}", new { }).ConfigureAwait(true) is { Success: true })
        {
            await LoadBudgetAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private Task ApproveBudgetAsync() => DecideAsync(true);

    [RelayCommand]
    private Task RejectBudgetAsync() => DecideAsync(false);

    private async Task DecideAsync(bool approve)
    {
        if (BudgetCentre?.Id is { } id
            && await SendAsync(HttpMethod.Post, CostCentreApi.DecideBudget(id), new CostBudgetDecisionRequest((int)BudgetYear, approve, DecisionNote)).ConfigureAwait(true) is { Success: true })
        {
            DecisionNote = null;
            await LoadBudgetAsync().ConfigureAwait(true);
        }
    }

    // ---- allocations ----

    [RelayCommand]
    private void NewTemplate()
    {
        (_templateId, SelectedTemplate, TplName, TplAccount, TplSource) = (null, null, null, null, CentreOptions.FirstOrDefault());
        Targets.ReplaceAll([new TargetRow(), new TargetRow()]);
    }

    [RelayCommand]
    private void AddTarget() => Targets.Add(new TargetRow());

    [RelayCommand]
    private async Task SaveTemplateAsync()
    {
        if (TplAccount?.Id is not { } account)
        {
            Show(T["CcTpl_ChooseAccount"], error: true);
            return;
        }

        var body = new SaveAllocationTemplateRequest(TplName ?? string.Empty, account, TplSource?.Id, true,
            Targets.Where(t => t.Centre?.Id is not null && t.Percent > 0).Select(t => new AllocationTargetInput(t.Centre!.Id!.Value, (decimal)t.Percent)).ToList());
        if (await SendAsync(_templateId is null ? HttpMethod.Post : HttpMethod.Put, _templateId is { } id ? CostCentreApi.Template(id) : CostCentreApi.Templates, body)
                .ConfigureAwait(true) is { Success: true })
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task RunTemplateAsync()
    {
        if (_templateId is { } id && await SendAsync(HttpMethod.Post, CostCentreApi.RunTemplate(id), new RunAllocationRequest(DateOnly.FromDateTime(RunMonth))).ConfigureAwait(true)
            is { Success: true })
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    private async Task<AccountingResult?> SendAsync(HttpMethod method, string route, object body)
    {
        try
        {
            var r = await api.SendJsonAsync<AccountingResult>(method, route, body).ConfigureAwait(true);
            Show(r is { Success: true } ? T["Users_Saved"] + (r.Number is { } n ? $" ({n})" : string.Empty) : r?.ErrorMessage ?? T["Common_Error"], r is not { Success: true });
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

/// <summary>A budget line: 12 editable months and the actual of the year.</summary>
public sealed partial class BudgetRow : ObservableObject
{
    public BudgetRow(Guid accountId, string account, IReadOnlyList<decimal> months, decimal actual)
    {
        (AccountId, Account, Actual) = (accountId, account, actual);
        (M1, M2, M3, M4, M5, M6, M7, M8, M9, M10, M11, M12) = ((double)months[0], (double)months[1], (double)months[2], (double)months[3], (double)months[4],
            (double)months[5], (double)months[6], (double)months[7], (double)months[8], (double)months[9], (double)months[10], (double)months[11]);
    }

    public Guid AccountId { get; }

    public string Account { get; }

    public decimal Actual { get; }

    [ObservableProperty]
    public partial double M1 { get; set; }

    [ObservableProperty]
    public partial double M2 { get; set; }

    [ObservableProperty]
    public partial double M3 { get; set; }

    [ObservableProperty]
    public partial double M4 { get; set; }

    [ObservableProperty]
    public partial double M5 { get; set; }

    [ObservableProperty]
    public partial double M6 { get; set; }

    [ObservableProperty]
    public partial double M7 { get; set; }

    [ObservableProperty]
    public partial double M8 { get; set; }

    [ObservableProperty]
    public partial double M9 { get; set; }

    [ObservableProperty]
    public partial double M10 { get; set; }

    [ObservableProperty]
    public partial double M11 { get; set; }

    [ObservableProperty]
    public partial double M12 { get; set; }

    public List<decimal> MonthValues() => new[] { M1, M2, M3, M4, M5, M6, M7, M8, M9, M10, M11, M12 }.Select(m => (decimal)m).ToList();
}

public sealed partial class TargetRow : ObservableObject
{
    [ObservableProperty]
    public partial OptionItem? Centre { get; set; }

    [ObservableProperty]
    public partial double Percent { get; set; }
}

public partial class CostCentresView
{
    public CostCentresView() => InitializeComponent();
}
