using CommunityToolkit.Mvvm.ComponentModel;
using ErpPos.Desktop.Shell;

namespace ErpPos.Desktop.Pages;

// Pages a menu entry can open on a given tab (erp-saas sub-menus point at one screen of a page).
// Each page's top TabControl binds SelectedIndex to TabIndex.

public sealed partial class PosSetupViewModel : INavTarget
{
    [ObservableProperty]
    public partial int TabIndex { get; set; }

    public void Go(int tab) => TabIndex = tab;
}

public sealed partial class StockViewModel : INavTarget
{
    [ObservableProperty]
    public partial int TabIndex { get; set; }

    public void Go(int tab) => TabIndex = tab;
}

public sealed partial class ProductionViewModel : INavTarget
{
    [ObservableProperty]
    public partial int TabIndex { get; set; }

    public void Go(int tab) => TabIndex = tab;
}

public sealed partial class InvoicesViewModel : INavTarget
{
    [ObservableProperty]
    public partial int TabIndex { get; set; }

    public void Go(int tab) => TabIndex = tab;
}

public sealed partial class SalesDocsViewModel : INavTarget
{
    [ObservableProperty]
    public partial int TabIndex { get; set; }

    public void Go(int tab) => TabIndex = tab;
}

public sealed partial class SettingsViewModel : INavTarget
{
    [ObservableProperty]
    public partial int TabIndex { get; set; }

    public void Go(int tab) => TabIndex = tab;
}

public sealed partial class TreasuryViewModel : INavTarget
{
    [ObservableProperty]
    public partial int TabIndex { get; set; }

    public void Go(int tab) => TabIndex = tab;
}

/// <summary>Products opened on one type, e.g. "Recipes" = composite dishes (the recipe is part of the product).</summary>
public sealed partial class ProductsViewModel : INavTarget
{
    public void Go(int tab) => KindFilter = KindFilters.FirstOrDefault(k => k.Value == tab) ?? KindFilters[0];
}

public sealed partial class AccountingViewModel : INavTarget
{
    public void Go(int tab) => SelectedTab = tab;
}

public sealed partial class EmployeesViewModel : INavTarget
{
    [ObservableProperty]
    public partial int TabIndex { get; set; }

    public void Go(int tab) => TabIndex = tab;
}

public sealed partial class InventorySetupViewModel : INavTarget
{
    [ObservableProperty]
    public partial int TabIndex { get; set; }

    public void Go(int tab) => TabIndex = tab;
}

public sealed partial class PurchasesViewModel : INavTarget
{
    [ObservableProperty]
    public partial int TabIndex { get; set; }

    public void Go(int tab) => TabIndex = tab;
}
