using System.IO;
using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Accounting.Contracts;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Accounting core (Phase 2 part 4): trial balance, account ledger, journals (from documents and
/// manual), the chart of accounts and the account mapping with its check.
/// </summary>
public sealed partial class AccountingViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    private static LocalizationManager T => LocalizationManager.Instance;

    private List<LedgerAccountDto> _accounts = [];

    public ObservableCollection<OptionItem> BranchOptions { get; } = [];

    /// <summary>Accounts that take postings, for pickers.</summary>
    public ObservableCollection<OptionItem> PostableAccounts { get; } = [];

    /// <summary>Header accounts and all others, for the parent picker.</summary>
    public ObservableCollection<OptionItem> ParentOptions { get; } = [];

    public IReadOnlyList<OptionItem> Classes { get; } =
        [new(null, "AccClass_0", 0), new(null, "AccClass_1", 1), new(null, "AccClass_2", 2), new(null, "AccClass_3", 3), new(null, "AccClass_4", 4)];

    public bool CanManage => api.PermissionLevel(AccountingPermissions.Manage) != PermissionMode.None;

    public bool CanJournal => api.PermissionLevel(AccountingPermissions.Journal) != PermissionMode.None;

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    [ObservableProperty]
    public partial int SelectedTab { get; set; }

    public void OnActivated()
    {
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(CanJournal));
        LoadCommand.Execute(null);
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var branches = await api.ListBranchesAsync().ConfigureAwait(true);
            BranchOptions.ReplaceAll([new OptionItem(null, "Trs_AllBranches"), .. branches.Select(b => new OptionItem(b.Id, b.Name))]);
            TbBranch ??= BranchOptions.FirstOrDefault();
            JeBranch ??= BranchOptions.FirstOrDefault();
            await LoadAccountsAsync().ConfigureAwait(true);
            await LoadTrialBalanceAsync().ConfigureAwait(true);
            await LoadJournalsAsync().ConfigureAwait(true);
            await LoadYearsAsync().ConfigureAwait(true);
            await LoadRecurringAsync().ConfigureAwait(true);
            if (CanManage)
            {
                await LoadMappingAsync().ConfigureAwait(true);
            }

            if (JeLines.Count == 0)
            {
                NewJournal();
            }
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    private async Task LoadAccountsAsync()
    {
        _accounts = await api.GetAsync<List<LedgerAccountDto>>(AccountingApi.Accounts).ConfigureAwait(true) ?? [];
        var keepLedger = LedgerAccount?.Id;
        PostableAccounts.ReplaceAll(_accounts.Where(a => a.IsPostable && a.IsActive).Select(a => new OptionItem(a.Id, $"{a.Code} · {a.Name}")));
        ParentOptions.ReplaceAll([OptionItem.None(), .. _accounts.Select(a => new OptionItem(a.Id, $"{a.Code} · {a.Name}"))]);
        LedgerAccount = PostableAccounts.FirstOrDefault(a => a.Id == keepLedger) ?? PostableAccounts.FirstOrDefault();
        ChartRows.ReplaceAll(_accounts.Select(a => new ChartRow(a, Classes, ParentOptions)));
        foreach (var line in JeLines)
        {
            line.Accounts = PostableAccounts;
        }
    }

    // ---- trial balance -------------------------------------------------------------------------

    public ObservableCollection<TrialRow> TrialRows { get; } = [];

    [ObservableProperty]
    public partial DateTime TbFrom { get; set; } = new(DateTime.Today.Year, 1, 1);

    [ObservableProperty]
    public partial DateTime TbTo { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial OptionItem? TbBranch { get; set; }

    [ObservableProperty]
    public partial string? TbSummary { get; set; }

    [ObservableProperty]
    public partial bool TbBalanced { get; set; } = true;

    [RelayCommand]
    private async Task LoadTrialBalanceAsync()
    {
        try
        {
            var tb = await api.GetAsync<TrialBalanceDto>(AccountingApi.TrialBalanceQuery(DateOnly.FromDateTime(TbFrom), DateOnly.FromDateTime(TbTo), TbBranch?.Id))
                .ConfigureAwait(true);
            if (tb is null)
            {
                return;
            }

            TrialRows.ReplaceAll(tb.Rows.Select(r => new TrialRow(r.AccountId, r.Code, r.Name, T["AccClass_" + r.Class], M(r.OpeningDebit), M(r.OpeningCredit),
                M(r.Debit), M(r.Credit), M(r.ClosingDebit), M(r.ClosingCredit))));
            TbBalanced = tb.Balanced;
            TbSummary = string.Format(T.Culture, T[tb.Balanced ? "Acc_TbBalanced" : "Acc_TbNotBalanced"], PosViewModel.Money(tb.TotalDebit),
                PosViewModel.Money(tb.TotalCredit));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    /// <summary>Opens the ledger of the account clicked in the trial balance.</summary>
    [RelayCommand]
    private async Task OpenLedgerAsync(TrialRow? row)
    {
        if (row is null)
        {
            return;
        }

        LedgerAccount = PostableAccounts.FirstOrDefault(a => a.Id == row.AccountId) ?? LedgerAccount;
        (LedgerFrom, LedgerTo) = (TbFrom, TbTo);
        SelectedTab = 1;
        await LoadLedgerAsync().ConfigureAwait(true);
    }

    private static string M(decimal v) => v == 0 ? string.Empty : PosViewModel.Money(v);

    // ---- ledger --------------------------------------------------------------------------------

    public ObservableCollection<LedgerRow> LedgerRows { get; } = [];

    [ObservableProperty]
    public partial OptionItem? LedgerAccount { get; set; }

    [ObservableProperty]
    public partial DateTime LedgerFrom { get; set; } = new(DateTime.Today.Year, 1, 1);

    [ObservableProperty]
    public partial DateTime LedgerTo { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? LedgerSummary { get; set; }

    [RelayCommand]
    private async Task LoadLedgerAsync()
    {
        if (LedgerAccount?.Id is not { } id)
        {
            return;
        }

        try
        {
            var l = await api.GetAsync<AccountLedgerDto>(AccountingApi.LedgerQuery(id, DateOnly.FromDateTime(LedgerFrom), DateOnly.FromDateTime(LedgerTo), TbBranch?.Id))
                .ConfigureAwait(true);
            if (l is null)
            {
                return;
            }

            LedgerRows.ReplaceAll(l.Rows.Select(r => new LedgerRow(r.JournalId, r.Date.ToString("d", T.Culture), r.Number, r.Reference ?? string.Empty, r.Description,
                M(r.Debit), M(r.Credit), PosViewModel.Money(r.Balance))));
            LedgerSummary = string.Format(T.Culture, T["Acc_LedgerSummary"], PosViewModel.Money(l.Opening), PosViewModel.Money(l.Debit), PosViewModel.Money(l.Credit),
                PosViewModel.Money(l.Closing));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task OpenJournalFromLedgerAsync(LedgerRow? row)
    {
        if (row is null)
        {
            return;
        }

        SelectedTab = 2;
        await ShowJournalAsync(row.JournalId).ConfigureAwait(true);
    }

    // ---- journals ------------------------------------------------------------------------------

    public ObservableCollection<JournalSummaryDto> Journals { get; } = [];

    public ObservableCollection<JournalLineRow> JournalLines { get; } = [];

    public IReadOnlyList<OptionItem> SourceFilters { get; } =
        [new(null, "Acc_SourceAll", 0), new(null, "Acc_SourcePos", 1), new(null, "Acc_SourceStock", 2), new(null, "Acc_SourceCash", 3), new(null, "Acc_SourceManual", 4)];

    [ObservableProperty]
    public partial DateTime JFrom { get; set; } = DateTime.Today.AddDays(-7);

    [ObservableProperty]
    public partial DateTime JTo { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial OptionItem? JSource { get; set; }

    [ObservableProperty]
    public partial string? JSearch { get; set; }

    [ObservableProperty]
    public partial JournalSummaryDto? SelectedJournal { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReverse))]
    public partial JournalDto? JournalDetail { get; set; }

    [ObservableProperty]
    public partial string? ReverseReason { get; set; }

    public bool CanReverse => CanJournal && JournalDetail is { Summary.SourceType: "manual", Summary.Status: 0, ReversalOfId: null };

    private List<JournalSummaryDto> _journals = [];

    [RelayCommand]
    private async Task LoadJournalsAsync()
    {
        try
        {
            _journals = await api.GetAsync<List<JournalSummaryDto>>(AccountingApi.JournalsQuery(DateOnly.FromDateTime(JFrom), DateOnly.FromDateTime(JTo)))
                .ConfigureAwait(true) ?? [];
            FilterJournals();
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    partial void OnJSourceChanged(OptionItem? value) => FilterJournals();

    partial void OnJSearchChanged(string? value) => FilterJournals();

    private void FilterJournals()
    {
        var q = JSearch?.Trim();
        Journals.ReplaceAll(_journals.Where(j => (JSource?.Value ?? 0) switch
        {
            1 => j.Kind == 1,
            2 => j.Kind == 2,
            3 => j.Kind == 3,
            4 => j.SourceType == "manual",
            _ => true,
        } && (string.IsNullOrEmpty(q) || j.Number.Contains(q, StringComparison.OrdinalIgnoreCase) || (j.Reference ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)
              || j.Description.Contains(q, StringComparison.OrdinalIgnoreCase))));
    }

    partial void OnSelectedJournalChanged(JournalSummaryDto? value)
    {
        if (value is not null)
        {
            _ = ShowJournalAsync(value.Id);
        }
    }

    private async Task ShowJournalAsync(Guid id)
    {
        try
        {
            JournalDetail = await api.GetAsync<JournalDto>(AccountingApi.Journal(id)).ConfigureAwait(true);
            JournalLines.ReplaceAll(JournalDetail?.Lines.Select(l => new JournalLineRow($"{l.AccountCode} · {l.AccountName}", l.Description ?? string.Empty,
                M(l.Debit), M(l.Credit), l.TaxBase is { } b ? PosViewModel.Money(b) : string.Empty)) ?? []);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task ReverseAsync()
    {
        if (JournalDetail is not { } j || string.IsNullOrWhiteSpace(ReverseReason))
        {
            Show(T["AccErr_journal_reason"], error: true);
            return;
        }

        if (await SendAsync(HttpMethod.Post, AccountingApi.Reverse(j.Summary.Id), new ReverseJournalRequest(null, ReverseReason.Trim())).ConfigureAwait(true))
        {
            ReverseReason = null;
            await LoadJournalsAsync().ConfigureAwait(true);
            await ShowJournalAsync(j.Summary.Id).ConfigureAwait(true);
        }
    }

    // ---- manual journal ------------------------------------------------------------------------

    public ObservableCollection<JournalEntryLine> JeLines { get; } = [];

    [ObservableProperty]
    public partial DateTime JeDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? JeDescription { get; set; }

    [ObservableProperty]
    public partial string? JeReference { get; set; }

    [ObservableProperty]
    public partial OptionItem? JeBranch { get; set; }

    [ObservableProperty]
    public partial bool JeOpening { get; set; }

    [ObservableProperty]
    public partial string? JeTotals { get; set; }

    [ObservableProperty]
    public partial bool JeBalanced { get; set; }

    [RelayCommand]
    private void NewJournal()
    {
        JeLines.Clear();
        AddLine();
        AddLine();
        (JeDescription, JeReference, JeOpening) = (null, null, false);
        UpdateTotals();
    }

    [RelayCommand]
    private void AddLine()
    {
        var line = new JournalEntryLine(PostableAccounts);
        line.PropertyChanged += (_, _) => UpdateTotals();
        JeLines.Add(line);
    }

    [RelayCommand]
    private void RemoveLine(JournalEntryLine? line)
    {
        if (line is not null && JeLines.Count > 2)
        {
            JeLines.Remove(line);
            UpdateTotals();
        }
    }

    private void UpdateTotals()
    {
        var d = JeLines.Sum(l => (decimal)l.Debit);
        var c = JeLines.Sum(l => (decimal)l.Credit);
        JeBalanced = d == c && d > 0;
        JeTotals = string.Format(T.Culture, T["Acc_JeTotals"], PosViewModel.Money(d), PosViewModel.Money(c), PosViewModel.Money(d - c));
    }

    [RelayCommand]
    private async Task SaveJournalAsync()
    {
        var lines = JeLines.Where(l => l.Account?.Id is not null && (l.Debit > 0 || l.Credit > 0))
            .Select(l => new ManualJournalLine(l.Account!.Id!.Value, (decimal)l.Debit, (decimal)l.Credit, l.Description, null)).ToList();
        var body = new CreateJournalRequest(DateOnly.FromDateTime(JeDate), JeDescription ?? string.Empty, JeReference, JeBranch?.Id, lines, JeOpening);
        if (await SendAsync(HttpMethod.Post, AccountingApi.Journals, body).ConfigureAwait(true))
        {
            NewJournal();
            await LoadJournalsAsync().ConfigureAwait(true);
            await LoadTrialBalanceAsync().ConfigureAwait(true);
        }
    }

    // ---- chart ---------------------------------------------------------------------------------

    public ObservableCollection<ChartRow> ChartRows { get; } = [];

    [RelayCommand]
    private void AddAccount() =>
        ChartRows.Insert(0, new ChartRow(new LedgerAccountDto(Guid.Empty, string.Empty, string.Empty, 4, null, 0, true, true, false, true), Classes, ParentOptions));

    [RelayCommand]
    private async Task SaveAccountAsync(ChartRow? row)
    {
        if (row is null)
        {
            return;
        }

        var body = new SaveLedgerAccountRequest(row.Code ?? string.Empty, row.Name ?? string.Empty, row.Class?.Value ?? 4, row.Parent?.Id, row.AllowManual, row.IsControl,
            row.IsActive);
        if (await SendAsync(row.Id == Guid.Empty ? HttpMethod.Post : HttpMethod.Put, row.Id == Guid.Empty ? AccountingApi.Accounts : $"{AccountingApi.Accounts}/{row.Id}",
                body).ConfigureAwait(true))
        {
            await LoadAccountsAsync().ConfigureAwait(true);
        }
    }

    // ---- mapping -------------------------------------------------------------------------------

    public ObservableCollection<MappingRow> MappingRows { get; } = [];

    public ObservableCollection<string> MappingProblems { get; } = [];

    [ObservableProperty]
    public partial bool MappingOk { get; set; }

    private readonly Dictionary<string, List<OptionItem>> _scopeChoices = [];

    [RelayCommand]
    private async Task LoadMappingAsync()
    {
        try
        {
            await LoadScopeChoicesAsync().ConfigureAwait(true);
            var keys = await api.GetAsync<List<MappingKeyDto>>(AccountingApi.Mapping).ConfigureAwait(true) ?? [];
            var rows = new List<MappingRow>();
            foreach (var k in keys)
            {
                rows.Add(new MappingRow(k.Key, k.Module, null, null, k.Default?.AccountId, PostableAccounts, [], k.MustBeZero));
                rows.AddRange(k.Overrides.Select(o => new MappingRow(k.Key, k.Module, o.ScopeType, o.ScopeId, o.AccountId, PostableAccounts,
                    _scopeChoices.GetValueOrDefault(o.ScopeType!) ?? [], false) { ScopeName = o.ScopeName }));
            }

            MappingRows.ReplaceAll(rows);
            var check = await api.GetAsync<MappingCheckDto>(AccountingApi.MappingCheck).ConfigureAwait(true);
            MappingProblems.ReplaceAll([
                .. check?.MissingKeys.Select(k => string.Format(T.Culture, T["Acc_MissingKey"], MappingRow.KeyLabel(k))) ?? [],
                .. check?.Clearing.Select(c => string.Format(T.Culture, T["Acc_ClearingNotZero"], c.AccountCode, c.AccountName, PosViewModel.Money(c.Balance))) ?? []]);
            MappingOk = check?.Ok ?? false;
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    private async Task LoadScopeChoicesAsync()
    {
        static List<OptionItem> Opts(IEnumerable<IdName>? items) =>
            items?.Select(x => new OptionItem(x.Id, string.IsNullOrWhiteSpace(x.Code) ? x.Name : $"{x.Code} · {x.Name}")).OrderBy(o => o.Text).ToList() ?? [];

        _scopeChoices[MappingScopes.Product] = Opts(await api.GetAsync<List<IdName>>(ErpPos.Inventory.Contracts.InventoryApi.Products + "?includeInactive=false").ConfigureAwait(true));
        _scopeChoices[MappingScopes.Category] = Opts(await api.GetAsync<List<IdName>>(ErpPos.Inventory.Contracts.InventoryApi.Categories).ConfigureAwait(true));
        _scopeChoices[MappingScopes.Warehouse] = Opts(await api.GetAsync<List<IdName>>(ErpPos.Inventory.Contracts.InventoryApi.Warehouses).ConfigureAwait(true));
        _scopeChoices[MappingScopes.Branch] = BranchOptions.Where(b => b.Id is not null).ToList();
        _scopeChoices[MappingScopes.PaymentMethod] = Opts(await api.GetAsync<List<IdName>>(ErpPos.Sales.Contracts.SalesApi.PaymentMethods).ConfigureAwait(true));
        _scopeChoices[MappingScopes.TaxCode] = Opts(await api.GetAsync<List<IdName>>(ErpPos.Settings.Contracts.SettingsApi.Taxes).ConfigureAwait(true));
        _scopeChoices[MappingScopes.MoneyAccount] = Opts(await api.GetAsync<List<IdName>>(ErpPos.Treasury.Contracts.TreasuryApi.Accounts).ConfigureAwait(true));
        _scopeChoices[MappingScopes.ExpenseCategory] = Opts(await api.GetAsync<List<IdName>>(ErpPos.Purchases.Contracts.ExpensesApi.Categories).ConfigureAwait(true));
    }

    /// <summary>Adds an override row under the key (choose the record and the account, then save).</summary>
    [RelayCommand]
    private void AddOverride(MappingRow? keyRow)
    {
        if (keyRow is null || keyRow.ScopeType is not null)
        {
            return;
        }

        var scopes = MappingKeys.Find(keyRow.Key)?.Scopes ?? [];
        if (scopes.Count == 0)
        {
            Show(T["Acc_NoOverrides"], error: true);
            return;
        }

        var row = new MappingRow(keyRow.Key, keyRow.Module, scopes[0], null, null, PostableAccounts, _scopeChoices.GetValueOrDefault(scopes[0]) ?? [], false)
        {
            ScopeTypes = scopes.Select(s => new OptionItem(null, "AccScope_" + s)).ToList(),
            IsNew = true,
        };
        row.ScopeTypeChanged += s => row.Records = _scopeChoices.GetValueOrDefault(s) ?? [];
        MappingRows.Insert(MappingRows.IndexOf(keyRow) + 1, row);
    }

    [RelayCommand]
    private async Task SaveMappingAsync(MappingRow? row)
    {
        if (row?.Account?.Id is not { } account)
        {
            return;
        }

        if (row.ScopeType is not null && row.Record?.Id is null)
        {
            Show(T["AccErr_mapping_scope"], error: true);
            return;
        }

        if (await SendAsync(HttpMethod.Put, AccountingApi.Mapping, new SaveMappingRequest(row.Key, row.ScopeType, row.Record?.Id, account)).ConfigureAwait(true))
        {
            await LoadMappingAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task RemoveMappingAsync(MappingRow? row)
    {
        if (row is null || row.ScopeType is null)
        {
            return;
        }

        if (row.IsNew)
        {
            MappingRows.Remove(row);
            return;
        }

        if (await SendAsync(HttpMethod.Put, AccountingApi.Mapping, new SaveMappingRequest(row.Key, row.ScopeType, row.Record?.Id, null)).ConfigureAwait(true))
        {
            await LoadMappingAsync().ConfigureAwait(true);
        }
    }

    // ---- VAT (Modelo A, tax summary) ------------------------------------------------------------

    public ObservableCollection<VatBoxRow> VatBoxes { get; } = [];

    public ObservableCollection<TaxSummaryRowDto> VatTaxes { get; } = [];

    [ObservableProperty]
    public partial DateTime VatMonth { get; set; } = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);

    [ObservableProperty]
    public partial bool VatInside { get; set; } = true;

    private VatReturnRequest VatRequest()
    {
        decimal? Typed(string box) => VatBoxes.FirstOrDefault(b => b.Box == box) is { IsManual: true, Typed: { } v } ? (decimal)v : null;
        return new VatReturnRequest(VatMonth.Year, VatMonth.Month, VatInside, Typed("03"), Typed("04"), Typed("05"), Typed("06"), Typed("07"), Typed("08"),
            Typed("09"), Typed("10"), Typed("16"), Typed("19"));
    }

    [RelayCommand]
    private async Task CalculateVatAsync()
    {
        try
        {
            var r = await api.SendJsonAsync<VatReturnDto>(HttpMethod.Post, VatApi.ModeloA, VatRequest()).ConfigureAwait(true);
            if (r is null)
            {
                return;
            }

            var typed = VatBoxes.Where(b => b.IsManual && b.Typed is not null).ToDictionary(b => b.Box, b => b.Typed);
            VatBoxes.ReplaceAll(ErpPos.Accounting.Contracts.VatBoxes.All.Select(box => new VatBoxRow(box, T["Vat_Box" + box],
                ErpPos.Accounting.Contracts.VatBoxes.Manual.Contains(box), r.Fields[box]) { Typed = typed.GetValueOrDefault(box) }));
            VatTaxes.ReplaceAll(r.Output);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task PrintModeloAAsync()
    {
        if (await Printing.DocumentPreview.ShowAsync(api, VatApi.ModeloAPrint, VatRequest(), "Acc_TabVat", ErpPos.Settings.Contracts.PrintSlots.Accounting)
                .ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    [RelayCommand]
    private async Task PrintTaxSummaryAsync()
    {
        var from = DateOnly.FromDateTime(VatMonth);
        if (await Printing.DocumentPreview.ShowAsync(api, VatApi.TaxSummaryQuery(from, from.AddMonths(1).AddDays(-1), print: true), "Vat_TaxSummary",
                ErpPos.Settings.Contracts.PrintSlots.Accounting).ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    // ---- recurring journals, import, budgets ----------------------------------------------------

    public IReadOnlyList<OptionItem> Frequencies { get; } = [new(null, "Rec_Freq0", 0), new(null, "Rec_Freq1", 1), new(null, "Rec_Freq2", 2)];

    public ObservableCollection<RecurringJournalDto> Recurring { get; } = [];

    public ObservableCollection<string> ImportProblems { get; } = [];

    [ObservableProperty]
    public partial OptionItem? JeFrequency { get; set; }

    [RelayCommand]
    private async Task LoadRecurringAsync() =>
        Recurring.ReplaceAll(await api.GetAsync<List<RecurringJournalDto>>(RecurringApi.Templates).ConfigureAwait(true) ?? []);

    [RelayCommand]
    private async Task SaveAsRecurringAsync()
    {
        var lines = JeLines.Where(l => l.Account?.Id is not null && (l.Debit > 0 || l.Credit > 0))
            .Select(l => new ManualJournalLine(l.Account!.Id!.Value, (decimal)l.Debit, (decimal)l.Credit, l.Description, null)).ToList();
        var body = new SaveRecurringJournalRequest(JeDescription ?? string.Empty, JeReference, (JeFrequency ?? Frequencies[0]).Value, DateOnly.FromDateTime(JeDate), null,
            JeBranch?.Id, true, lines);
        if (await SendAsync(HttpMethod.Post, RecurringApi.Templates, body).ConfigureAwait(true))
        {
            NewJournal();
            await LoadRecurringAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task RunRecurringAsync()
    {
        try
        {
            var r = await api.SendJsonAsync<JournalImportReport>(HttpMethod.Post, RecurringApi.RunDue, new { }).ConfigureAwait(true);
            ImportProblems.ReplaceAll(r?.Errors ?? []);
            Show(string.Format(T.Culture, T["Rec_Ran"], r?.Created ?? 0), error: r is null || r.Errors.Count > 0);
            await LoadRecurringAsync().ConfigureAwait(true);
            await LoadJournalsAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task ImportJournalsAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "CSV|*.csv;*.txt|*.*|*.*" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var r = await api.SendJsonAsync<JournalImportReport>(HttpMethod.Post, RecurringApi.Import,
                new ImportJournalsRequest(await File.ReadAllTextAsync(dialog.FileName).ConfigureAwait(true), StatementDateFormat)).ConfigureAwait(true);
            if (r is null)
            {
                Show(T["Common_Error"], error: true);
                return;
            }

            ImportProblems.ReplaceAll([.. r.Duplicates.Select(d => string.Format(T.Culture, T["Imp_Duplicate"], d)), .. r.Errors]);
            Show(string.Format(T.Culture, T["Imp_Report"], r.Rows, r.Created, r.Duplicates.Count, r.Errors.Count), error: r.Duplicates.Count + r.Errors.Count > 0);
            await LoadJournalsAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    public ObservableCollection<BudgetMonth> BudgetMonths { get; } = [];

    public ObservableCollection<BudgetLineDto> BudgetRows { get; } = [];

    [ObservableProperty]
    public partial OptionItem? BudgetAccount { get; set; }

    [ObservableProperty]
    public partial double BudgetYear { get; set; } = DateTime.Today.Year;

    [RelayCommand]
    private async Task LoadBudgetsAsync()
    {
        try
        {
            var rows = await api.GetAsync<List<BudgetLineDto>>($"{RecurringApi.Budgets}?year={(int)BudgetYear}").ConfigureAwait(true) ?? [];
            BudgetRows.ReplaceAll(rows);
            BudgetMonths.ReplaceAll(Enumerable.Range(1, 12).Select(m => new BudgetMonth(m, new DateTime(2000, m, 1).ToString("MMM", T.Culture),
                (double)(rows.FirstOrDefault(r => r.AccountId == BudgetAccount?.Id && r.Month == m)?.Amount ?? 0))));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    partial void OnBudgetAccountChanged(OptionItem? value) => _ = LoadBudgetsAsync();

    [RelayCommand]
    private async Task SaveBudgetAsync()
    {
        if (BudgetAccount?.Id is { } account && await SendAsync(HttpMethod.Put, RecurringApi.Budgets,
                new SaveBudgetRequest(account, null, (int)BudgetYear, BudgetMonths.Select(m => (decimal)m.Amount).ToList())).ConfigureAwait(true))
        {
            await LoadBudgetsAsync().ConfigureAwait(true);
        }
    }

    // ---- VAT settlement / bank reconciliation --------------------------------------------------

    [RelayCommand]
    private async Task SettleVatAsync()
    {
        if (await SendAsync(HttpMethod.Post, SettlementApi.VatSettlement, new VatSettlementRequest(VatMonth.Year, VatMonth.Month)).ConfigureAwait(true))
        {
            await LoadTrialBalanceAsync().ConfigureAwait(true);
        }
    }

    public ObservableCollection<BankStatementDto> BankStatements { get; } = [];

    public ObservableCollection<StatementLineDto> StatementLines { get; } = [];

    public ObservableCollection<OpenLedgerLineDto> OpenLedger { get; } = [];

    public IReadOnlyList<OptionItem> StatementPresets { get; } = [new(null, "Bank_Preset0", 0), new(null, "Bank_Preset1", 1), new(null, "Bank_Preset2", 2)];

    [ObservableProperty]
    public partial OptionItem? BankAccount { get; set; }

    [ObservableProperty]
    public partial OptionItem? StatementPreset { get; set; }

    [ObservableProperty]
    public partial string? StatementDateFormat { get; set; } = "dd/MM/yyyy";

    [ObservableProperty]
    public partial double StatementClosing { get; set; }

    [ObservableProperty]
    public partial BankStatementDto? SelectedStatement { get; set; }

    [ObservableProperty]
    public partial StatementLineDto? SelectedStatementLine { get; set; }

    [ObservableProperty]
    public partial OpenLedgerLineDto? SelectedLedgerLine { get; set; }

    [ObservableProperty]
    public partial string? ReconcileSummary { get; set; }

    partial void OnBankAccountChanged(OptionItem? value) => _ = LoadStatementsAsync();

    partial void OnSelectedStatementChanged(BankStatementDto? value) => _ = LoadReconciliationAsync();

    private async Task LoadStatementsAsync()
    {
        if (BankAccount?.Id is not { } id)
        {
            return;
        }

        BankStatements.ReplaceAll(await api.GetAsync<List<BankStatementDto>>($"{ReconciliationApi.Statements}?accountId={id}").ConfigureAwait(true) ?? []);
        SelectedStatement = BankStatements.FirstOrDefault();
    }

    private async Task LoadReconciliationAsync()
    {
        if (SelectedStatement is not { } s)
        {
            StatementLines.Clear();
            OpenLedger.Clear();
            ReconcileSummary = null;
            return;
        }

        var r = await api.GetAsync<ReconciliationDto>(ReconciliationApi.Statement(s.Id)).ConfigureAwait(true);
        StatementLines.ReplaceAll(r?.Lines ?? []);
        OpenLedger.ReplaceAll(r?.OpenLedger ?? []);
        ReconcileSummary = r is null ? null : string.Format(T.Culture, T["Bank_Summary"], PosViewModel.Money(r.Statement.ClosingBalance), PosViewModel.Money(r.LedgerBalance),
            PosViewModel.Money(r.Difference), r.Statement.Matched, r.Statement.Lines);
    }

    [RelayCommand]
    private async Task ImportStatementAsync()
    {
        if (BankAccount?.Id is not { } account)
        {
            Show(T["AccErr_bank_account"], error: true);
            return;
        }

        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "CSV|*.csv;*.txt|*.*|*.*" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var csv = await File.ReadAllTextAsync(dialog.FileName).ConfigureAwait(true);
        var body = new ImportStatementRequest(account, csv, StatementPreset?.Value ?? 0, StatementDateFormat, (decimal)StatementClosing, Path.GetFileName(dialog.FileName));
        if (await SendAsync(HttpMethod.Post, ReconciliationApi.Statements, body).ConfigureAwait(true))
        {
            await LoadStatementsAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task AutoMatchAsync()
    {
        if (SelectedStatement is { } s && await SendAsync(HttpMethod.Post, ReconciliationApi.AutoMatch(s.Id), new { }).ConfigureAwait(true))
        {
            await LoadStatementsAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task MatchLineAsync()
    {
        if (SelectedStatementLine is { } line && SelectedLedgerLine is { } ledger
            && await SendAsync(HttpMethod.Post, ReconciliationApi.Match(line.Id), new MatchLineRequest(ledger.JournalLineId)).ConfigureAwait(true))
        {
            await LoadReconciliationAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task UnmatchLineAsync()
    {
        if (SelectedStatementLine is { MatchedJournalLineId: not null } line
            && await SendAsync(HttpMethod.Post, ReconciliationApi.Match(line.Id), new MatchLineRequest(null)).ConfigureAwait(true))
        {
            await LoadReconciliationAsync().ConfigureAwait(true);
        }
    }

    // ---- statements --------------------------------------------------------------------------

    public IReadOnlyList<OptionItem> ReportKinds { get; } = ReportsApi.Kinds.Select((k, i) => new OptionItem(null, "Rep_" + k, i)).ToList();

    public ObservableCollection<ReportLine> ReportLines { get; } = [];

    public ObservableCollection<string> ReportHeaders { get; } = [];

    [ObservableProperty]
    public partial OptionItem? ReportKind { get; set; }

    [ObservableProperty]
    public partial DateTime ReportFrom { get; set; } = new(DateTime.Today.Year, 1, 1);

    [ObservableProperty]
    public partial DateTime ReportTo { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial bool ReportCompare { get; set; }

    [ObservableProperty]
    public partial string? ReportTitle { get; set; }

    private string ReportQuery(bool print) => ReportsApi.Query(ReportsApi.Kinds[ReportKind?.Value ?? 0], DateOnly.FromDateTime(ReportFrom), DateOnly.FromDateTime(ReportTo),
        TbBranch?.Id, ReportCompare, print);

    [RelayCommand]
    private async Task ShowReportAsync()
    {
        ReportKind ??= ReportKinds[0];
        try
        {
            var r = await api.GetAsync<ReportDto>(ReportQuery(false)).ConfigureAwait(true);
            if (r is null)
            {
                return;
            }

            ReportTitle = $"{r.Title} — {r.Subtitle}";
            ReportHeaders.ReplaceAll(Enumerable.Range(0, 6).Select(i => i < r.Columns.Count ? r.Columns[i] : string.Empty));
            ReportLines.ReplaceAll(r.Rows.Select(row => new ReportLine(row.Code is { } c && row.Level == 2 ? $"{c}  {row.Label}" : row.Label, new System.Windows.Thickness(row.Level * 16, 0, 0, 0),
                row.Level == 0 || row.IsTotal ? System.Windows.FontWeights.SemiBold : System.Windows.FontWeights.Normal,
                Enumerable.Range(0, 6).Select(i => i < row.Values.Count && row.Values[i] is { } v ? PosViewModel.Money(v) : string.Empty).ToList())));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task PrintReportAsync()
    {
        ReportKind ??= ReportKinds[0];
        if (await Printing.DocumentPreview.ShowAsync(api, ReportQuery(true), "Rep_" + ReportsApi.Kinds[ReportKind.Value], ErpPos.Settings.Contracts.PrintSlots.Accounting)
                .ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    [RelayCommand]
    private async Task PrintJournalAsync()
    {
        if (JournalDetail is { } j && await Printing.DocumentPreview.ShowAsync(api, ReportsApi.JournalVoucher(j.Summary.Id), "Acc_Journal",
                ErpPos.Settings.Contracts.PrintSlots.Accounting).ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    // ---- fiscal years ----------------------------------------------------------------------------

    public ObservableCollection<FiscalYearDto> Years { get; } = [];

    public ObservableCollection<PeriodRow> Periods { get; } = [];

    public IReadOnlyList<OptionItem> PeriodStatuses { get; } = [new(null, "Period_0", 0), new(null, "Period_1", 1), new(null, "Period_2", 2)];

    public bool CanClose => api.PermissionLevel(FiscalPermissions.Close) != PermissionMode.None;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(YearIsOpen), nameof(YearIsClosed))]
    public partial FiscalYearDto? SelectedYear { get; set; }

    public bool YearIsOpen => SelectedYear is { Status: 0 };

    public bool YearIsClosed => SelectedYear is { Status: 1 };

    [ObservableProperty]
    public partial DateTime NewYearStart { get; set; } = new(DateTime.Today.Year, 1, 1);

    [RelayCommand]
    private async Task LoadYearsAsync()
    {
        try
        {
            var keep = SelectedYear?.Id;
            Years.ReplaceAll(await api.GetAsync<List<FiscalYearDto>>(FiscalApi.Years).ConfigureAwait(true) ?? []);
            SelectedYear = Years.FirstOrDefault(y => y.Id == keep) ?? Years.FirstOrDefault();
            OnPropertyChanged(nameof(CanClose));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    partial void OnSelectedYearChanged(FiscalYearDto? value) =>
        Periods.ReplaceAll(value?.Periods.Select(p => new PeriodRow(p.Id, p.Number, $"{p.StartDate.ToString("MMMM yyyy", T.Culture)}",
            PeriodStatuses.First(s => s.Value == p.Status), PeriodStatuses)) ?? []);

    [RelayCommand]
    private async Task CreateYearAsync()
    {
        if (await SendAsync(HttpMethod.Post, FiscalApi.Years, new CreateFiscalYearRequest(DateOnly.FromDateTime(NewYearStart))).ConfigureAwait(true))
        {
            await LoadYearsAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task SavePeriodAsync(PeriodRow? row)
    {
        if (row?.Status is { } status && await SendAsync(HttpMethod.Put, FiscalApi.Period(row.Id), new SetPeriodStatusRequest(status.Value)).ConfigureAwait(true))
        {
            await LoadYearsAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task CloseYearAsync()
    {
        if (SelectedYear is { } y && await SendAsync(HttpMethod.Post, FiscalApi.Close(y.Id), new { }).ConfigureAwait(true))
        {
            await LoadYearsAsync().ConfigureAwait(true);
            await LoadTrialBalanceAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task ReopenYearAsync()
    {
        if (SelectedYear is { } y && await SendAsync(HttpMethod.Post, FiscalApi.Reopen(y.Id), new { }).ConfigureAwait(true))
        {
            await LoadYearsAsync().ConfigureAwait(true);
            await LoadTrialBalanceAsync().ConfigureAwait(true);
        }
    }

    // ---- shared --------------------------------------------------------------------------------

    private async Task<bool> SendAsync(HttpMethod method, string route, object body)
    {
        try
        {
            var r = await api.SendJsonAsync<AccountingResult>(method, route, body).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                var key = T["AccErr_" + (r?.ErrorCode ?? "failed").Replace('.', '_')];
                Show(key.StartsWith('[') ? r?.ErrorMessage ?? T["Common_Error"] : key, error: true);
                return false;
            }

            Show(r.Number is { } n ? string.Format(T.Culture, T["Trs_SavedNumber"], n) : T["Users_Saved"], error: false);
            return true;
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
            return false;
        }
    }

    private void Show(string text, bool error) => (Message, MessageIsError) = (text, error);
}

/// <summary>Any list item with an id, an optional code and a name (products, categories, warehouses, taxes …).</summary>
public sealed record IdName(Guid Id, string? Code, string Name);

/// <summary>One Modelo A box: calculated, or typed by the user (then <see cref="Typed"/> wins on the next calculation).</summary>
public sealed partial class VatBoxRow(string box, string text, bool isManual, decimal amount) : ObservableObject
{
    public string Box { get; } = box;

    public string Text { get; } = text;

    public bool IsManual { get; } = isManual;

    public string Amount { get; } = PosViewModel.Money(amount);

    [ObservableProperty]
    public partial double? Typed { get; set; }
}

public sealed partial class BudgetMonth(int month, string name, double amount) : ObservableObject
{
    public int Month { get; } = month;

    public string Name { get; } = name;

    [ObservableProperty]
    public partial double Amount { get; set; } = amount;
}

public sealed record ReportLine(string Label, System.Windows.Thickness Indent, System.Windows.FontWeight Weight, IReadOnlyList<string> Values)
{
    public string V0 => Values[0];

    public string V1 => Values[1];

    public string V2 => Values[2];

    public string V3 => Values[3];

    public string V4 => Values[4];

    public string V5 => Values[5];
}

public sealed partial class PeriodRow(Guid id, int number, string name, OptionItem status, IReadOnlyList<OptionItem> statuses) : ObservableObject
{
    public Guid Id { get; } = id;

    public int Number { get; } = number;

    public string Name { get; } = name;

    public IReadOnlyList<OptionItem> Statuses { get; } = statuses;

    [ObservableProperty]
    public partial OptionItem? Status { get; set; } = status;
}

public sealed record TrialRow(Guid AccountId, string Code, string Name, string Class, string OpeningDebit, string OpeningCredit, string Debit, string Credit,
    string ClosingDebit, string ClosingCredit);

public sealed record LedgerRow(Guid JournalId, string Date, string Number, string Reference, string Description, string Debit, string Credit, string Balance);

public sealed record JournalLineRow(string Account, string Description, string Debit, string Credit, string TaxBase);

public sealed partial class JournalEntryLine(ObservableCollection<OptionItem> accounts) : ObservableObject
{
    [ObservableProperty]
    public partial ObservableCollection<OptionItem> Accounts { get; set; } = accounts;

    [ObservableProperty]
    public partial OptionItem? Account { get; set; }

    [ObservableProperty]
    public partial double Debit { get; set; }

    [ObservableProperty]
    public partial double Credit { get; set; }

    [ObservableProperty]
    public partial string? Description { get; set; }

    partial void OnDebitChanged(double value)
    {
        if (value > 0)
        {
            Credit = 0;
        }
    }

    partial void OnCreditChanged(double value)
    {
        if (value > 0)
        {
            Debit = 0;
        }
    }
}

public sealed partial class ChartRow : ObservableObject
{
    public ChartRow(LedgerAccountDto a, IReadOnlyList<OptionItem> classes, ObservableCollection<OptionItem> parents)
    {
        (Id, Classes, Parents, Level, IsPostable) = (a.Id, classes, parents, a.Level, a.IsPostable);
        (Code, Name, AllowManual, IsControl, IsActive) = (a.Code, a.Name, a.AllowManual, a.IsControl, a.IsActive);
        Class = classes.FirstOrDefault(c => c.Value == a.Class);
        Parent = parents.FirstOrDefault(p => p.Id == a.ParentId) ?? parents.FirstOrDefault();
    }

    public Guid Id { get; }

    public int Level { get; }

    public bool IsPostable { get; }

    /// <summary>Indent by level, so the chart reads as a tree.</summary>
    public System.Windows.Thickness Indent => new(Math.Max(0, Level - 1) * 14, 1, 8, 1);

    public IReadOnlyList<OptionItem> Classes { get; }

    public ObservableCollection<OptionItem> Parents { get; }

    [ObservableProperty]
    public partial string? Code { get; set; }

    [ObservableProperty]
    public partial string? Name { get; set; }

    [ObservableProperty]
    public partial OptionItem? Class { get; set; }

    [ObservableProperty]
    public partial OptionItem? Parent { get; set; }

    [ObservableProperty]
    public partial bool AllowManual { get; set; }

    [ObservableProperty]
    public partial bool IsControl { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }
}

/// <summary>A mapping key's company account (ScopeType null) or one override under it.</summary>
public sealed partial class MappingRow : ObservableObject
{
    public MappingRow(string key, string module, string? scopeType, Guid? scopeId, Guid? accountId, ObservableCollection<OptionItem> accounts,
        List<OptionItem> records, bool mustBeZero)
    {
        (Key, Module, ScopeType, Accounts, MustBeZero) = (key, module, scopeType, accounts, mustBeZero);
        Account = accounts.FirstOrDefault(a => a.Id == accountId);
        Records = records;
        Record = records.FirstOrDefault(r => r.Id == scopeId) ?? (scopeId is { } id ? new OptionItem(id, "?") : null);
    }

    public event Action<string>? ScopeTypeChanged;

    public string Key { get; }

    public string Module { get; }

    public bool MustBeZero { get; }

    public bool IsDefault => ScopeType is null;

    public bool IsNew { get; init; }

    public string ModuleLabel => LocalizationManager.Instance["AccModule_" + Module];

    public string Label => IsDefault ? KeyLabel(Key) : LocalizationManager.Instance["AccScope_" + ScopeType];

    public string? ScopeName { get; init; }

    public static string KeyLabel(string key)
    {
        var t = LocalizationManager.Instance["AccKey_" + key.Replace('.', '_')];
        return t.StartsWith('[') ? key : t;
    }

    public ObservableCollection<OptionItem> Accounts { get; }

    public IReadOnlyList<OptionItem> ScopeTypes { get; init; } = [];

    [ObservableProperty]
    public partial string? ScopeType { get; set; }

    /// <summary>For a new override: the chosen kind of record.</summary>
    public OptionItem? ScopeTypeOption
    {
        get => ScopeTypes.FirstOrDefault(s => s.Text == "AccScope_" + ScopeType);
        set
        {
            if (value is null)
            {
                return;
            }

            ScopeType = value.Text["AccScope_".Length..];
            Record = null;
            ScopeTypeChanged?.Invoke(ScopeType);
            OnPropertyChanged(nameof(Label));
        }
    }

    [ObservableProperty]
    public partial List<OptionItem> Records { get; set; }

    [ObservableProperty]
    public partial OptionItem? Record { get; set; }

    [ObservableProperty]
    public partial OptionItem? Account { get; set; }
}

public partial class AccountingView
{
    public AccountingView() => InitializeComponent();
}
