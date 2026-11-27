using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Inventory.Contracts;
using ErpPos.Sales.Contracts;
using ErpPos.Treasury.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>POS setup (erp-saas POS settings): payment methods and the money account each one goes to, tills, discount limit and walk-in customer.</summary>
public sealed partial class PosSetupViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    public ObservableCollection<PaymentMethodRow> Methods { get; } = [];

    public ObservableCollection<TillRow> Tills { get; } = [];

    public ObservableCollection<OptionItem> AccountOptions { get; } = [];

    public ObservableCollection<OptionItem> BranchOptions { get; } = [];

    public ObservableCollection<OptionItem> WarehouseOptions { get; } = [];

    public ObservableCollection<OptionItem> CustomerOptions { get; } = [];

    public IReadOnlyList<OptionItem> PayKinds { get; } =
        [new(null, "PayKind_0", 0), new(null, "PayKind_1", 1), new(null, "PayKind_2", 2), new(null, "PayKind_3", 3), new(null, "PayKind_4", 4)];

    [ObservableProperty]
    public partial double MaxDiscount { get; set; }

    [ObservableProperty]
    public partial OptionItem? WalkIn { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated() => LoadCommand.Execute(null);

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var accounts = await api.GetAsync<List<MoneyAccountDto>>(TreasuryApi.Accounts).ConfigureAwait(true) ?? [];
            AccountOptions.ReplaceAll([OptionItem.None(), .. accounts.Where(a => a.Kind != 3).Select(a => new OptionItem(a.Id, $"{a.Code} · {a.Name}"))]);
            var methods = await api.GetAsync<List<PaymentMethodDto>>(SalesApi.PaymentMethods + "?includeInactive=true").ConfigureAwait(true) ?? [];
            Methods.ReplaceAll(methods.Select(m => new PaymentMethodRow(m, PayKinds, AccountOptions)));

            var branches = await api.ListBranchesAsync().ConfigureAwait(true);
            BranchOptions.ReplaceAll(branches.Select(b => new OptionItem(b.Id, b.Name)));
            var warehouses = await api.GetAsync<List<WarehouseDto>>(InventoryApi.Warehouses).ConfigureAwait(true) ?? [];
            WarehouseOptions.ReplaceAll([OptionItem.None(), .. warehouses.Where(w => w.AllowSales && w.IsActive && w.BranchId != null)
                .Select(w => new OptionItem(w.Id, $"{w.BranchName} · {w.Name}"))]);
            var tills = await api.GetAsync<List<TillDto>>(SalesApi.Tills).ConfigureAwait(true) ?? [];
            Tills.ReplaceAll(tills.Select(t => new TillRow(t, BranchOptions, WarehouseOptions)));

            var customers = await api.GetAsync<List<CustomerDto>>(SalesApi.Customers).ConfigureAwait(true) ?? [];
            CustomerOptions.ReplaceAll([OptionItem.None(), .. customers.Select(c => new OptionItem(c.Id, c.Name))]);
            var settings = await api.GetAsync<PosSettingsDto>(SalesApi.Settings).ConfigureAwait(true);
            MaxDiscount = (double)(settings?.MaxDiscountPercent ?? 10);
            WalkIn = CustomerOptions.FirstOrDefault(c => c.Id == settings?.WalkInCustomerId) ?? CustomerOptions[0];
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void AddMethod() =>
        Methods.Add(new PaymentMethodRow(new PaymentMethodDto(Guid.Empty, string.Empty, string.Empty, 1, false, Methods.Count + 1, true), PayKinds, AccountOptions));

    [RelayCommand]
    private async Task SaveMethodAsync(PaymentMethodRow? row)
    {
        if (row is null)
        {
            return;
        }

        var body = new SavePaymentMethodRequest(row.Code ?? string.Empty, row.Name ?? string.Empty, row.Kind?.Value ?? 0, row.NeedsReference, (int)row.Sort, row.IsActive, row.Account?.Id);
        await SaveAsync(row.Id == Guid.Empty ? HttpMethod.Post : HttpMethod.Put,
            row.Id == Guid.Empty ? SalesApi.PaymentMethods : $"{SalesApi.PaymentMethods}/{row.Id}", body).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task SaveTillAsync(TillRow? row) => row?.Branch?.Id is not { } branch
        ? Task.CompletedTask
        : SaveAsync(HttpMethod.Put, $"{SalesApi.Tills}/{row.Id}", new SaveTillRequest(branch, row.Name ?? string.Empty, row.Warehouse?.Id, row.IsActive));

    [RelayCommand]
    private Task SaveSettingsAsync() =>
        SaveAsync(HttpMethod.Put, SalesApi.Settings, new PosSettingsDto((decimal)MaxDiscount, WalkIn?.Id));

    private async Task SaveAsync(HttpMethod method, string route, object body)
    {
        try
        {
            var r = await api.SendJsonAsync<SalesResultDto>(method, route, body).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                var key = LocalizationManager.Instance["PosErr_" + (r?.ErrorCode ?? "failed").Replace('.', '_')];
                Show(key.StartsWith('[') ? r?.ErrorMessage ?? LocalizationManager.Instance["Common_Error"] : key, error: true);
                return;
            }

            Show(LocalizationManager.Instance["Users_Saved"], error: false);
            await LoadAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    private void Show(string text, bool error) => (Message, MessageIsError) = (text, error);
}

public sealed partial class PaymentMethodRow : ObservableObject
{
    public PaymentMethodRow(PaymentMethodDto m, IReadOnlyList<OptionItem> kinds, ObservableCollection<OptionItem> accounts)
    {
        (Id, Kinds, Accounts) = (m.Id, kinds, accounts);
        (Code, Name, NeedsReference, Sort, IsActive) = (m.Code, m.Name, m.NeedsReference, m.Sort, m.IsActive);
        Kind = kinds.FirstOrDefault(k => k.Value == m.Kind) ?? kinds[0];
        Account = accounts.FirstOrDefault(a => a.Id == m.AccountId) ?? accounts.FirstOrDefault();
    }

    public Guid Id { get; }

    public IReadOnlyList<OptionItem> Kinds { get; }

    public ObservableCollection<OptionItem> Accounts { get; }

    [ObservableProperty]
    public partial string? Code { get; set; }

    [ObservableProperty]
    public partial string? Name { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCash))]
    public partial OptionItem? Kind { get; set; }

    /// <summary>Cash always goes to the till's drawer: no account to choose.</summary>
    public bool IsCash => Kind?.Value is 0 or 4;

    [ObservableProperty]
    public partial bool NeedsReference { get; set; }

    [ObservableProperty]
    public partial double Sort { get; set; }

    [ObservableProperty]
    public partial OptionItem? Account { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }
}

public sealed partial class TillRow : ObservableObject
{
    public TillRow(TillDto t, ObservableCollection<OptionItem> branches, ObservableCollection<OptionItem> warehouses)
    {
        (Id, Code, Branches, Warehouses) = (t.Id, t.Code, branches, warehouses);
        (Name, IsActive) = (t.Name, t.IsActive);
        Branch = branches.FirstOrDefault(b => b.Id == t.BranchId);
        Warehouse = warehouses.FirstOrDefault(w => w.Id == t.WarehouseId) ?? warehouses.FirstOrDefault();
    }

    public Guid Id { get; }

    public string Code { get; }

    public ObservableCollection<OptionItem> Branches { get; }

    public ObservableCollection<OptionItem> Warehouses { get; }

    [ObservableProperty]
    public partial string? Name { get; set; }

    [ObservableProperty]
    public partial OptionItem? Branch { get; set; }

    [ObservableProperty]
    public partial OptionItem? Warehouse { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }
}

public partial class PosSetupView
{
    public PosSetupView() => InitializeComponent();
}
