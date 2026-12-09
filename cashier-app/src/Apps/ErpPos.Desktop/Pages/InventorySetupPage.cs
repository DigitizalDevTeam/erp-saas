using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Inventory.Contracts;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>Inventory setup: categories, units, conversions, warehouses and who may use which warehouse.</summary>
public sealed partial class InventorySetupViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    public ObservableCollection<CategoryRow> Categories { get; } = [];

    public ObservableCollection<UnitRow> Units { get; } = [];

    public ObservableCollection<ConversionRow> Conversions { get; } = [];

    public ObservableCollection<WarehouseRow> Warehouses { get; } = [];

    /// <summary>Per branch: the warehouse the kitchen and the bar take stock from.</summary>
    public ObservableCollection<ZoneSourceRow> ZoneSources { get; } = [];

    public ObservableCollection<OptionItem> ParentOptions { get; } = [];

    public ObservableCollection<OptionItem> UnitOptions { get; } = [];

    public ObservableCollection<OptionItem> BranchOptions { get; } = [];

    public ObservableCollection<OptionItem> UserOptions { get; } = [];

    public ObservableCollection<AccessRow> Access { get; } = [];

    public IReadOnlyList<OptionItem> Zones { get; } = [new(null, "Zone_0", 0), new(null, "Zone_1", 1), new(null, "Zone_2", 2)];

    public IReadOnlyList<OptionItem> UnitKinds { get; } =
        [new(null, "UnitKind_0", 0), new(null, "UnitKind_1", 1), new(null, "UnitKind_2", 2), new(null, "UnitKind_3", 3), new(null, "UnitKind_4", 4), new(null, "UnitKind_5", 5)];

    public IReadOnlyList<OptionItem> WarehouseKinds { get; } =
        [new(null, "WarehouseKind_0", 0), new(null, "WarehouseKind_1", 1), new(null, "WarehouseKind_2", 2), new(null, "WarehouseKind_3", 3)];

    [ObservableProperty]
    public partial OptionItem? AccessUser { get; set; }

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
            var categories = await api.GetAsync<List<CategoryDto>>(InventoryApi.Categories).ConfigureAwait(true) ?? [];
            var units = await api.GetAsync<List<UnitDto>>(InventoryApi.Units).ConfigureAwait(true) ?? [];
            var conversions = await api.GetAsync<List<UnitConversionDto>>(InventoryApi.Conversions).ConfigureAwait(true) ?? [];
            var warehouses = await api.GetAsync<List<WarehouseDto>>(InventoryApi.Warehouses).ConfigureAwait(true) ?? [];
            var branches = await api.ListBranchesAsync().ConfigureAwait(true);

            ParentOptions.Clear();
            ParentOptions.Add(OptionItem.None());
            categories.ForEach(c => ParentOptions.Add(new OptionItem(c.Id, c.Path)));
            Categories.Clear();
            categories.ForEach(c => Categories.Add(new CategoryRow(c, ParentOptions, Zones)));

            UnitOptions.Clear();
            units.Where(u => u.IsActive).ToList().ForEach(u => UnitOptions.Add(new OptionItem(u.Id, $"{u.Name} ({u.Symbol})")));
            Units.Clear();
            units.ForEach(u => Units.Add(new UnitRow(u, UnitKinds)));
            Conversions.Clear();
            conversions.ForEach(c => Conversions.Add(new ConversionRow(c, UnitOptions)));

            BranchOptions.Clear();
            BranchOptions.Add(new OptionItem(null, "Inv_Central"));
            branches.ForEach(b => BranchOptions.Add(new OptionItem(b.Id, b.Name)));
            Warehouses.Clear();
            warehouses.ForEach(w => Warehouses.Add(new WarehouseRow(w, BranchOptions, WarehouseKinds)));

            var sources = await api.GetAsync<List<ZoneSourcesDto>>(StockRuleApi.ZoneSources).ConfigureAwait(true) ?? [];
            ZoneSources.ReplaceAll(branches.Select(b =>
            {
                List<OptionItem> options = [new OptionItem(null, "InvSetup_DefaultWarehouse"), .. warehouses
                    .Where(w => w.BranchId == b.Id && w.AllowSales && w.IsActive).Select(w => new OptionItem(w.Id, w.Name))];
                var saved = sources.FirstOrDefault(s => s.BranchId == b.Id);
                return new ZoneSourceRow(b.Id, b.Name, options)
                {
                    Kitchen = options.FirstOrDefault(o => o.Id == saved?.KitchenWarehouseId) ?? options[0],
                    Bar = options.FirstOrDefault(o => o.Id == saved?.BarWarehouseId) ?? options[0],
                };
            }));

            if (UserOptions.Count == 0 && api.HasRole("admin"))
            {
                (await api.ListUsersAsync().ConfigureAwait(true)).ForEach(u => UserOptions.Add(new OptionItem(u.Id, u.DisplayName)));
            }

            if (AccessUser is not null)
            {
                await LoadAccessAsync().ConfigureAwait(true);
            }
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    // ---- add rows -----------------------------------------------------------------------------

    [RelayCommand]
    private void AddCategory() => Categories.Insert(0, new CategoryRow(new CategoryDto(Guid.Empty, null, string.Empty, string.Empty, true, 0, null, 0, true, 0), ParentOptions, Zones));

    [RelayCommand]
    private void AddUnit() => Units.Insert(0, new UnitRow(new UnitDto(Guid.Empty, string.Empty, string.Empty, 0, 0, true), UnitKinds));

    [RelayCommand]
    private void AddConversion() => Conversions.Insert(0, new ConversionRow(new UnitConversionDto(Guid.Empty, null, Guid.Empty, string.Empty, Guid.Empty, string.Empty, 1), UnitOptions));

    [RelayCommand]
    private void AddWarehouse() => Warehouses.Insert(0, new WarehouseRow(new WarehouseDto(Guid.Empty, string.Empty, string.Empty, null, null, 0, null, true, null, Warehouses.Count, true), BranchOptions, WarehouseKinds));

    // ---- save rows ----------------------------------------------------------------------------

    [RelayCommand]
    private Task SaveCategoryAsync(CategoryRow? row) => row is null ? Task.CompletedTask : SaveAsync(row.Id, InventoryApi.Categories,
        new SaveCategoryRequest(row.Parent?.Id, row.Name, row.ShowOnPos, row.Zone?.Value ?? 0, row.DefaultTaxCodeId, row.Sort, row.IsActive));

    [RelayCommand]
    private Task SaveUnitAsync(UnitRow? row) => row is null ? Task.CompletedTask : SaveAsync(row.Id, InventoryApi.Units,
        new SaveUnitRequest(row.Name, row.Symbol, row.Kind?.Value ?? 0, (int)row.Decimals, row.IsActive));

    [RelayCommand]
    private Task SaveConversionAsync(ConversionRow? row) => row?.From?.Id is not { } from || row.To?.Id is not { } to ? Task.CompletedTask
        : SaveAsync(row.Id, InventoryApi.Conversions, new SaveUnitConversionRequest(null, from, to, (decimal)row.Factor));

    [RelayCommand]
    private Task SaveWarehouseAsync(WarehouseRow? row) => row is null ? Task.CompletedTask : SaveAsync(row.Id, InventoryApi.Warehouses,
        new SaveWarehouseRequest(row.Code, row.Name, row.Branch?.Id, row.Kind?.Value ?? 0, row.Address, row.AllowSales, null, row.Sort, row.IsActive));

    private async Task SaveAsync(Guid id, string route, object body)
    {
        var t = LocalizationManager.Instance;
        try
        {
            var isNew = id == Guid.Empty;
            var result = await api.SendJsonAsync<InventoryResult>(isNew ? HttpMethod.Post : HttpMethod.Put, isNew ? route : $"{route}/{id}", body).ConfigureAwait(true);
            if (result is { Success: true })
            {
                await LoadAsync().ConfigureAwait(true);
                Show(t["Users_Saved"], error: false);
                return;
            }

            Report(result);
        }
        catch (HttpRequestException)
        {
            Show(t["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task SaveZoneSourceAsync(ZoneSourceRow? row)
    {
        if (row is null)
        {
            return;
        }

        try
        {
            var result = await api.SendJsonAsync<InventoryResult>(HttpMethod.Put, StockRuleApi.ZoneSources,
                new ZoneSourcesDto(row.BranchId, row.Kitchen?.Id, row.Bar?.Id)).ConfigureAwait(true);
            if (result is { Success: true })
            {
                Show(LocalizationManager.Instance["Users_Saved"], error: false);
                return;
            }

            Report(result);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    // ---- warehouse access ---------------------------------------------------------------------

    partial void OnAccessUserChanged(OptionItem? value) => _ = LoadAccessAsync();

    private async Task LoadAccessAsync()
    {
        Access.Clear();
        if (AccessUser?.Id is not { } user)
        {
            return;
        }

        try
        {
            var mine = (await api.GetAsync<List<UserWarehouseDto>>($"{InventoryApi.UserWarehouses}/{user}").ConfigureAwait(true) ?? []).ToDictionary(w => w.WarehouseId);
            foreach (var w in Warehouses.Where(w => w.Id != Guid.Empty))
            {
                var row = mine.GetValueOrDefault(w.Id);
                Access.Add(new AccessRow(w.Id, $"{w.Name} · {w.Branch?.Label}", w.Branch?.Id)
                {
                    IsAssigned = row is not null,
                    IsDefault = row?.IsDefault ?? false,
                    CanSell = row?.CanSell ?? true,
                    CanReceive = row?.CanReceive ?? true,
                    CanTransfer = row?.CanTransfer ?? true,
                });
            }
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task SaveAccessAsync()
    {
        if (AccessUser?.Id is not { } user)
        {
            return;
        }

        var request = new SaveUserWarehousesRequest(Access.Where(a => a.IsAssigned)
            .Select(a => new UserWarehouseDto(a.WarehouseId, a.Label, a.BranchId, a.IsDefault, a.CanSell, a.CanReceive, a.CanTransfer)).ToList());
        try
        {
            var result = await api.SendJsonAsync<InventoryResult>(HttpMethod.Put, $"{InventoryApi.UserWarehouses}/{user}", request).ConfigureAwait(true);
            if (result is { Success: true })
            {
                Show(LocalizationManager.Instance["Users_Saved"], error: false);
                return;
            }

            Report(result);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    private void Report(InventoryResult? result)
    {
        var t = LocalizationManager.Instance;
        var text = t["Inv_Err_" + (result?.ErrorCode ?? "failed").Replace('.', '_')];
        Show(text.StartsWith('[') ? result?.ErrorMessage ?? t["Common_Error"] : text, error: true);
    }

    private void Show(string text, bool error)
    {
        Message = text;
        MessageIsError = error;
    }
}

public sealed partial class CategoryRow : ObservableObject
{
    public CategoryRow(CategoryDto c, IReadOnlyList<OptionItem> parents, IReadOnlyList<OptionItem> zones)
    {
        Id = c.Id;
        Products = c.Products;
        DefaultTaxCodeId = c.DefaultTaxCodeId;
        Parents = parents.Where(p => p.Id != c.Id || c.Id == Guid.Empty).ToList();
        Zones = zones;
        Name = c.Name;
        Parent = Parents.FirstOrDefault(p => p.Id == c.ParentId) ?? (Parents.Count > 0 ? Parents[0] : null);
        Zone = zones.FirstOrDefault(z => z.Value == c.ProductionZone);
        ShowOnPos = c.ShowOnPos;
        Sort = c.Sort;
        IsActive = c.IsActive;
    }

    public Guid Id { get; }

    public int Products { get; }

    public Guid? DefaultTaxCodeId { get; }

    public IReadOnlyList<OptionItem> Parents { get; }

    public IReadOnlyList<OptionItem> Zones { get; }

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial OptionItem? Parent { get; set; }

    [ObservableProperty]
    public partial OptionItem? Zone { get; set; }

    [ObservableProperty]
    public partial bool ShowOnPos { get; set; }

    [ObservableProperty]
    public partial int Sort { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }
}

public sealed partial class UnitRow(UnitDto u, IReadOnlyList<OptionItem> kinds) : ObservableObject
{
    public Guid Id { get; } = u.Id;

    public IReadOnlyList<OptionItem> Kinds { get; } = kinds;

    [ObservableProperty]
    public partial string Name { get; set; } = u.Name;

    [ObservableProperty]
    public partial string Symbol { get; set; } = u.Symbol;

    [ObservableProperty]
    public partial OptionItem? Kind { get; set; } = kinds.FirstOrDefault(k => k.Value == u.Kind);

    [ObservableProperty]
    public partial double Decimals { get; set; } = u.Decimals;

    [ObservableProperty]
    public partial bool IsActive { get; set; } = u.IsActive;
}

public sealed partial class ConversionRow(UnitConversionDto c, IReadOnlyList<OptionItem> units) : ObservableObject
{
    public Guid Id { get; } = c.Id;

    public IReadOnlyList<OptionItem> Units { get; } = units;

    /// <summary>Existing conversions keep their units (only the factor changes).</summary>
    public bool IsNew => c.Id == Guid.Empty;

    [ObservableProperty]
    public partial OptionItem? From { get; set; } = units.FirstOrDefault(u => u.Id == c.FromUnitId);

    [ObservableProperty]
    public partial OptionItem? To { get; set; } = units.FirstOrDefault(u => u.Id == c.ToUnitId);

    [ObservableProperty]
    public partial double Factor { get; set; } = (double)c.Factor;
}

/// <summary>A branch with its kitchen and bar source warehouses ("default warehouse" = not set).</summary>
public sealed partial class ZoneSourceRow(Guid branchId, string branch, IReadOnlyList<OptionItem> options) : ObservableObject
{
    public Guid BranchId { get; } = branchId;

    public string Branch { get; } = branch;

    public IReadOnlyList<OptionItem> Options { get; } = options;

    [ObservableProperty]
    public partial OptionItem? Kitchen { get; set; }

    [ObservableProperty]
    public partial OptionItem? Bar { get; set; }
}

public sealed partial class WarehouseRow(WarehouseDto w, IReadOnlyList<OptionItem> branches, IReadOnlyList<OptionItem> kinds) : ObservableObject
{
    public Guid Id { get; } = w.Id;

    public IReadOnlyList<OptionItem> Branches { get; } = branches;

    public IReadOnlyList<OptionItem> Kinds { get; } = kinds;

    [ObservableProperty]
    public partial string Code { get; set; } = w.Code;

    [ObservableProperty]
    public partial string Name { get; set; } = w.Name;

    [ObservableProperty]
    public partial OptionItem? Branch { get; set; } = branches.FirstOrDefault(b => b.Id == w.BranchId);

    [ObservableProperty]
    public partial OptionItem? Kind { get; set; } = kinds.FirstOrDefault(k => k.Value == w.Kind);

    [ObservableProperty]
    public partial string? Address { get; set; } = w.Address;

    [ObservableProperty]
    public partial bool AllowSales { get; set; } = w.AllowSales;

    [ObservableProperty]
    public partial int Sort { get; set; } = w.Sort;

    [ObservableProperty]
    public partial bool IsActive { get; set; } = w.IsActive;
}

/// <summary>One warehouse in the access list of the chosen user.</summary>
public sealed partial class AccessRow(Guid warehouseId, string label, Guid? branchId) : ObservableObject
{
    public Guid WarehouseId { get; } = warehouseId;

    public string Label { get; } = label;

    public Guid? BranchId { get; } = branchId;

    [ObservableProperty]
    public partial bool IsAssigned { get; set; }

    [ObservableProperty]
    public partial bool IsDefault { get; set; }

    [ObservableProperty]
    public partial bool CanSell { get; set; }

    [ObservableProperty]
    public partial bool CanReceive { get; set; }

    [ObservableProperty]
    public partial bool CanTransfer { get; set; }
}

public partial class InventorySetupView
{
    public InventorySetupView() => InitializeComponent();
}
