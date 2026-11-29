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

    public ObservableCollection<AreaRow> AreaRows { get; } = [];

    public ObservableCollection<TableRow> TableRows { get; } = [];

    public ObservableCollection<OptionItem> AreaOptions { get; } = [];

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

            var areas = await api.GetAsync<List<DiningAreaDto>>(RestaurantApi.Areas).ConfigureAwait(true) ?? [];
            AreaRows.ReplaceAll(areas.Select(a => new AreaRow(a, BranchOptions)));
            AreaOptions.ReplaceAll(areas.Select(a => new OptionItem(a.Id, $"{branches.FirstOrDefault(b => b.Id == a.BranchId)?.Name} · {a.Name}")));
            var tables = await api.GetAsync<List<DiningTableDto>>(RestaurantApi.Tables).ConfigureAwait(true) ?? [];
            TableRows.ReplaceAll(tables.Select(t => new TableRow(t, AreaOptions)));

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
    private void AddArea() => AreaRows.Add(new AreaRow(new DiningAreaDto(Guid.Empty, BranchOptions.FirstOrDefault()?.Id ?? Guid.Empty, string.Empty, AreaRows.Count + 1, true), BranchOptions));

    [RelayCommand]
    private Task SaveAreaAsync(AreaRow? row) => row?.Branch?.Id is not { } branch ? Task.CompletedTask
        : SaveAsync(row.Id == Guid.Empty ? HttpMethod.Post : HttpMethod.Put, row.Id == Guid.Empty ? RestaurantApi.Areas : $"{RestaurantApi.Areas}/{row.Id}",
            new SaveDiningAreaRequest(branch, row.Name ?? string.Empty, (int)row.Sort, row.IsActive));

    [RelayCommand]
    private void AddTable()
    {
        var last = TableRows.LastOrDefault();
        var next = int.TryParse(last?.Name, out var n) ? (n + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
        TableRows.Add(new TableRow(new DiningTableDto(Guid.Empty, last?.Area?.Id ?? AreaOptions.FirstOrDefault()?.Id ?? Guid.Empty, Guid.Empty, next, 4, TableRows.Count + 1, true), AreaOptions));
    }

    [RelayCommand]
    private Task SaveTableAsync(TableRow? row) => row?.Area?.Id is not { } area ? Task.CompletedTask
        : SaveAsync(row.Id == Guid.Empty ? HttpMethod.Post : HttpMethod.Put, row.Id == Guid.Empty ? RestaurantApi.Tables : $"{RestaurantApi.Tables}/{row.Id}",
            new SaveDiningTableRequest(area, row.Name ?? string.Empty, (int)row.Seats, (int)row.Sort, row.IsActive));

    // ---- floor designer --------------------------------------------------------------------------

    public ObservableCollection<LayoutTile> LayoutTiles { get; } = [];

    [ObservableProperty]
    public partial OptionItem? LayoutArea { get; set; }

    [ObservableProperty]
    public partial LayoutTile? SelectedTile { get; set; }

    partial void OnLayoutAreaChanged(OptionItem? value) => _ = LoadLayoutAsync();

    private async Task LoadLayoutAsync()
    {
        if (LayoutArea?.Id is not { } area)
        {
            LayoutTiles.Clear();
            return;
        }

        var tables = (await api.GetAsync<List<DiningTableDto>>(RestaurantApi.Tables).ConfigureAwait(true) ?? []).Where(t => t.AreaId == area && t.IsActive)
            .OrderBy(t => t.Sort).ToList();
        LayoutTiles.ReplaceAll(tables.Select((t, i) => new LayoutTile(t, i)));
        SelectedTile = LayoutTiles.FirstOrDefault();
    }

    [RelayCommand]
    private async Task SaveLayoutAsync()
    {
        foreach (var t in LayoutTiles)
        {
            t.Snap();
        }

        await SaveAsync(HttpMethod.Put, RestaurantApi.Layout, new SaveTableLayoutRequest(LayoutTiles.Select(t => t.ToItem()).ToList())).ConfigureAwait(true);
        await LoadLayoutAsync().ConfigureAwait(true);
    }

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

public sealed partial class AreaRow : ObservableObject
{
    public AreaRow(DiningAreaDto a, ObservableCollection<OptionItem> branches)
    {
        (Id, Branches, Name, Sort, IsActive) = (a.Id, branches, a.Name, a.Sort, a.IsActive);
        Branch = branches.FirstOrDefault(b => b.Id == a.BranchId) ?? branches.FirstOrDefault();
    }

    public Guid Id { get; }

    public ObservableCollection<OptionItem> Branches { get; }

    [ObservableProperty]
    public partial OptionItem? Branch { get; set; }

    [ObservableProperty]
    public partial string? Name { get; set; }

    [ObservableProperty]
    public partial double Sort { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }
}

public sealed partial class TableRow : ObservableObject
{
    public TableRow(DiningTableDto t, ObservableCollection<OptionItem> areas)
    {
        (Id, Areas, Name, Seats, Sort, IsActive) = (t.Id, areas, t.Name, t.Seats, t.Sort, t.IsActive);
        Area = areas.FirstOrDefault(a => a.Id == t.AreaId) ?? areas.FirstOrDefault();
    }

    public Guid Id { get; }

    public ObservableCollection<OptionItem> Areas { get; }

    [ObservableProperty]
    public partial OptionItem? Area { get; set; }

    [ObservableProperty]
    public partial string? Name { get; set; }

    [ObservableProperty]
    public partial double Seats { get; set; }

    [ObservableProperty]
    public partial double Sort { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }
}

/// <summary>A table on the floor designer: dragged in pixels, saved on the 40 px grid.</summary>
public sealed partial class LayoutTile(DiningTableDto t, int index) : ObservableObject
{
    public const double Grid = 40;

    public Guid TableId { get; } = t.Id;

    public string Name { get; } = t.Name;

    // Tables not placed yet start in a row at the top.
    [ObservableProperty]
    public partial double Left { get; set; } = (t.PosX ?? (index % 10) * 3) * Grid;

    [ObservableProperty]
    public partial double Top { get; set; } = (t.PosY ?? (index / 10) * 3) * Grid;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PxWidth), nameof(Corners))]
    public partial double Units { get; set; } = t.Width;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PxHeight), nameof(Corners))]
    public partial double UnitsHigh { get; set; } = t.Height;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Corners))]
    public partial bool IsRound { get; set; } = t.Shape == 1;

    public double PxWidth => Math.Max(1, Units) * Grid - 6;

    public double PxHeight => Math.Max(1, UnitsHigh) * Grid - 6;

    public System.Windows.CornerRadius Corners => IsRound ? new System.Windows.CornerRadius(Math.Min(PxWidth, PxHeight) / 2) : new System.Windows.CornerRadius(8);

    public void Move(double dx, double dy) => (Left, Top) = (Math.Max(0, Left + dx), Math.Max(0, Top + dy));

    /// <summary>Snaps to the grid when the drag ends.</summary>
    public void Snap() => (Left, Top) = (Math.Round(Left / Grid) * Grid, Math.Round(Top / Grid) * Grid);

    public TableLayoutItem ToItem() =>
        new(TableId, (int)Math.Round(Left / Grid), (int)Math.Round(Top / Grid), (int)Math.Max(1, Units), (int)Math.Max(1, UnitsHigh), IsRound ? 1 : 0);
}

public partial class PosSetupView
{
    public PosSetupView() => InitializeComponent();

    private void OnTableDrag(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        if (sender is System.Windows.FrameworkElement { DataContext: LayoutTile tile })
        {
            tile.Move(e.HorizontalChange, e.VerticalChange);
        }
    }

    private void OnTableDropped(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (sender is System.Windows.FrameworkElement { DataContext: LayoutTile tile })
        {
            tile.Snap();
        }
    }
}
