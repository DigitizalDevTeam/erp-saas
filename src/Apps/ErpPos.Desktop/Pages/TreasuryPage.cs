using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;
using ErpPos.Treasury.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Treasury core (PLAN decision 12, Phase 2): bank, cash and mobile-money accounts with their balance,
/// the statement of an account, and receipts / payments / transfers. Till drawers move on the POS.
/// </summary>
public sealed partial class TreasuryViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    public ObservableCollection<MoneyAccountRow> Accounts { get; } = [];

    public ObservableCollection<OptionItem> BranchOptions { get; } = [];

    /// <summary>Accounts for the statement (drawers included).</summary>
    public ObservableCollection<OptionItem> AllAccounts { get; } = [];

    /// <summary>Accounts receipts, payments and transfers may use (no drawers).</summary>
    public ObservableCollection<OptionItem> EntryAccounts { get; } = [];

    public ObservableCollection<StatementRow> Statement { get; } = [];

    public IReadOnlyList<OptionItem> AccountKinds { get; } =
        [new(null, "MoneyAcc_0", 0), new(null, "MoneyAcc_1", 1), new(null, "MoneyAcc_2", 2)];

    public IReadOnlyList<OptionItem> EntryTypes { get; } =
        [new(null, "Trs_Receipt", 0), new(null, "Trs_Payment", 1), new(null, "Trs_Transfer", 2)];

    public bool CanManage => api.PermissionLevel(TreasuryPermissions.Manage) != PermissionMode.None;

    [ObservableProperty]
    public partial OptionItem? StatementAccount { get; set; }

    [ObservableProperty]
    public partial DateTime StatementFrom { get; set; } = DateTime.Today.AddDays(-30);

    [ObservableProperty]
    public partial DateTime StatementTo { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? StatementSummary { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EntryIsTransfer), nameof(EntryAccountLabel))]
    public partial OptionItem? EntryType { get; set; }

    public bool EntryIsTransfer => EntryType?.Value == 2;

    public string EntryAccountLabel => LocalizationManager.Instance[EntryIsTransfer ? "Trs_FromAccount" : "Trs_Account"];

    [ObservableProperty]
    public partial OptionItem? EntryAccount { get; set; }

    [ObservableProperty]
    public partial OptionItem? EntryToAccount { get; set; }

    [ObservableProperty]
    public partial double EntryAmount { get; set; }

    [ObservableProperty]
    public partial DateTime EntryDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? EntryCounterparty { get; set; }

    [ObservableProperty]
    public partial string? EntryCategory { get; set; }

    [ObservableProperty]
    public partial string? EntryReference { get; set; }

    [ObservableProperty]
    public partial string? EntryNote { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated()
    {
        EntryType ??= EntryTypes[0];
        OnPropertyChanged(nameof(CanManage));
        LoadCommand.Execute(null);
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var branches = await api.ListBranchesAsync().ConfigureAwait(true);
            BranchOptions.ReplaceAll([new OptionItem(null, "Trs_AllBranches"), .. branches.Select(b => new OptionItem(b.Id, b.Name))]);
            var accounts = await api.GetAsync<List<MoneyAccountDto>>(TreasuryApi.Accounts + "?includeInactive=true").ConfigureAwait(true) ?? [];
            Accounts.ReplaceAll(accounts.Select(a => new MoneyAccountRow(a, AccountKinds, BranchOptions)));

            var keep = StatementAccount?.Id;
            AllAccounts.ReplaceAll(accounts.Select(a => new OptionItem(a.Id, $"{a.Code} · {a.Name}")));
            StatementAccount = AllAccounts.FirstOrDefault(a => a.Id == keep) ?? AllAccounts.FirstOrDefault();
            var (from, to) = (EntryAccount?.Id, EntryToAccount?.Id);
            EntryAccounts.ReplaceAll(accounts.Where(a => a.IsActive && a.Kind != 3).Select(a => new OptionItem(a.Id, $"{a.Code} · {a.Name}")));
            EntryAccount = EntryAccounts.FirstOrDefault(a => a.Id == from) ?? EntryAccounts.FirstOrDefault();
            EntryToAccount = EntryAccounts.FirstOrDefault(a => a.Id == to) ?? EntryAccounts.Skip(1).FirstOrDefault();
            await LoadStatementAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void AddAccount() =>
        Accounts.Add(new MoneyAccountRow(new MoneyAccountDto(Guid.Empty, string.Empty, string.Empty, 1, null, null, null, null, "MZN", true, null, 0), AccountKinds, BranchOptions));

    [RelayCommand]
    private async Task SaveAccountAsync(MoneyAccountRow? row)
    {
        if (row is null)
        {
            return;
        }

        var body = new SaveMoneyAccountRequest(row.Code ?? string.Empty, row.Name ?? string.Empty, row.IsDrawer ? 3 : row.Kind?.Value ?? 1, row.Branch?.Id,
            row.BankName, row.AccountNumber, row.IsActive, null);
        await SendAsync(row.Id == Guid.Empty ? HttpMethod.Post : HttpMethod.Put, row.Id == Guid.Empty ? TreasuryApi.Accounts : $"{TreasuryApi.Accounts}/{row.Id}", body)
            .ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task LoadStatementAsync()
    {
        if (StatementAccount?.Id is not { } id || api.PermissionLevel(TreasuryPermissions.View) == PermissionMode.None)
        {
            Statement.Clear();
            return;
        }

        try
        {
            var s = await api.GetAsync<AccountStatementDto>(TreasuryApi.Statement(id, DateOnly.FromDateTime(StatementFrom), DateOnly.FromDateTime(StatementTo))).ConfigureAwait(true);
            if (s is null)
            {
                return;
            }

            var t = LocalizationManager.Instance;
            Statement.ReplaceAll(s.Movements.Select(m => new StatementRow(m.BusinessDate.ToString("d", t.Culture), m.Number ?? string.Empty, t["MoneyKind_" + m.Kind],
                string.Join(" · ", new[] { m.Counterparty, m.Category, m.Note, m.Reference }.Where(x => !string.IsNullOrWhiteSpace(x))),
                m.Direction == 0 ? PosViewModel.Money(m.Amount) : string.Empty, m.Direction == 1 ? PosViewModel.Money(m.Amount) : string.Empty,
                PosViewModel.Money(m.Balance ?? 0))));
            StatementSummary = string.Format(t.Culture, t["Trs_StatementSummary"], PosViewModel.Money(s.Opening), PosViewModel.Money(s.In),
                PosViewModel.Money(s.Out), PosViewModel.Money(s.Closing));
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task SaveEntryAsync()
    {
        if (EntryAccount?.Id is not { } account)
        {
            return;
        }

        var date = DateOnly.FromDateTime(EntryDate);
        var ok = EntryType?.Value switch
        {
            2 when EntryToAccount?.Id is { } to => await SendAsync(HttpMethod.Post, TreasuryApi.Transfers,
                new CreateTransferRequest(account, to, date, (decimal)EntryAmount, EntryReference, EntryNote)).ConfigureAwait(true),
            2 => false,
            var v => await SendAsync(HttpMethod.Post, v == 1 ? TreasuryApi.Payments : TreasuryApi.Receipts,
                new CreateMoneyEntryRequest(account, date, (decimal)EntryAmount, EntryCounterparty, EntryCategory, EntryReference, EntryNote)).ConfigureAwait(true),
        };
        if (ok)
        {
            (EntryAmount, EntryCounterparty, EntryCategory, EntryReference, EntryNote) = (0, null, null, null, null);
        }
    }

    private async Task<bool> SendAsync(HttpMethod method, string route, object body)
    {
        try
        {
            var r = await api.SendJsonAsync<TreasuryResult>(method, route, body).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                var key = LocalizationManager.Instance["TrsErr_" + (r?.ErrorCode ?? "failed").Replace('.', '_')];
                Show(key.StartsWith('[') ? r?.ErrorMessage ?? LocalizationManager.Instance["Common_Error"] : key, error: true);
                return false;
            }

            Show(r.Number is { } n ? string.Format(LocalizationManager.Instance.Culture, LocalizationManager.Instance["Trs_SavedNumber"], n) : LocalizationManager.Instance["Users_Saved"], error: false);
            await LoadAsync().ConfigureAwait(true);
            return true;
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
            return false;
        }
    }

    private void Show(string text, bool error) => (Message, MessageIsError) = (text, error);
}

public sealed partial class MoneyAccountRow : ObservableObject
{
    public MoneyAccountRow(MoneyAccountDto a, IReadOnlyList<OptionItem> kinds, ObservableCollection<OptionItem> branches)
    {
        (Id, Kinds, Branches, IsDrawer) = (a.Id, kinds, branches, a.Kind == 3);
        (Code, Name, BankName, AccountNumber, IsActive) = (a.Code, a.Name, a.BankName, a.AccountNumber, a.IsActive);
        Kind = kinds.FirstOrDefault(k => k.Value == a.Kind) ?? new OptionItem(null, "MoneyAcc_3", 3);
        Branch = branches.FirstOrDefault(b => b.Id == a.BranchId) ?? branches.FirstOrDefault();
        BalanceText = PosViewModel.Money(a.Balance);
    }

    public Guid Id { get; }

    public bool IsDrawer { get; }

    public IReadOnlyList<OptionItem> Kinds { get; }

    public ObservableCollection<OptionItem> Branches { get; }

    public string BalanceText { get; }

    [ObservableProperty]
    public partial string? Code { get; set; }

    [ObservableProperty]
    public partial string? Name { get; set; }

    [ObservableProperty]
    public partial OptionItem? Kind { get; set; }

    [ObservableProperty]
    public partial OptionItem? Branch { get; set; }

    [ObservableProperty]
    public partial string? BankName { get; set; }

    [ObservableProperty]
    public partial string? AccountNumber { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }
}

public sealed record StatementRow(string Date, string Number, string Kind, string Text, string In, string Out, string Balance);

public partial class TreasuryView
{
    public TreasuryView() => InitializeComponent();
}
