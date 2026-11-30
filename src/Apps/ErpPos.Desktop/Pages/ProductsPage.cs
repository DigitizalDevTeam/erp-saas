using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;
using ErpPos.Inventory.Contracts;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>Products (PRODUCTS-INVENTORY §3.2): full-width list (like erp-saas); add / edit open the tabbed form in its own window.</summary>
public sealed partial class ProductsViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    public ObservableCollection<ProductSummary> Products { get; } = [];

    public ObservableCollection<UnitDto> Units { get; } = [];

    public ObservableCollection<OptionItem> CategoryOptions { get; } = [];

    public ObservableCollection<OptionItem> UnitOptions { get; } = [];

    public ObservableCollection<TaxChoice> Taxes { get; } = [];

    public ObservableCollection<BarcodeRow> Barcodes { get; } = [];

    public IReadOnlyList<OptionItem> Kinds { get; } =
    [
        new(null, "ProductKind_0", 0), new(null, "ProductKind_1", 1), new(null, "ProductKind_2", 2),
        new(null, "ProductKind_3", 3), new(null, "ProductKind_4", 4),
    ];

    /// <summary>Kind filter of the list: first entry = all kinds.</summary>
    public IReadOnlyList<OptionItem> KindFilters { get; } =
    [
        new(null, "Products_AllKinds", -1), new(null, "ProductKind_0", 0), new(null, "ProductKind_1", 1), new(null, "ProductKind_2", 2),
        new(null, "ProductKind_3", 3), new(null, "ProductKind_4", 4),
    ];

    public IReadOnlyList<OptionItem> Trackings { get; } = [new(null, "Tracking_0", 0), new(null, "Tracking_1", 1), new(null, "Tracking_2", 2)];

    public IReadOnlyList<OptionItem> LotPolicies { get; } = [new(null, "FEFO", 0), new(null, "FIFO", 1), new(null, "LIFO", 2)];

    public IReadOnlyList<OptionItem> SerialKinds { get; } = [new(null, "SerialKind_0", 0), new(null, "SerialKind_1", 1), new(null, "SerialKind_2", 2)];

    public IReadOnlyList<OptionItem> Zones { get; } = [new(null, "Zone_0", 0), new(null, "Zone_1", 1), new(null, "Zone_2", 2)];

    public bool CanManage => api.PermissionLevel(InventoryPermissions.ProductsManage) != PermissionMode.None;

    private ProductCompositionEditor? _composition;

    /// <summary>Variants, options, kit and recipe of the open product.</summary>
    public ProductCompositionEditor Composition => _composition ??= new ProductCompositionEditor(api, Report);

    [ObservableProperty]
    public partial string? Search { get; set; }

    [ObservableProperty]
    public partial OptionItem? KindFilter { get; set; }

    [ObservableProperty]
    public partial bool IncludeInactive { get; set; }

    /// <summary>Rows of the full-width list (the summary plus display texts).</summary>
    public ObservableCollection<ProductRow> Rows { get; } = [];

    /// <summary>Category filter of the list: first entry = all categories.</summary>
    public ObservableCollection<OptionItem> CategoryFilters { get; } = [];

    [ObservableProperty]
    public partial OptionItem? CategoryFilter { get; set; }

    [ObservableProperty]
    public partial string? ListSummary { get; set; }

    /// <summary>The page opens the product window when this fires (add or edit).</summary>
    public event EventHandler? EditorRequested;

    [ObservableProperty]
    public partial ProductSummary? Selected { get; set; }

    [ObservableProperty]
    public partial bool HasForm { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    // ---- form ---------------------------------------------------------------------------------

    private Guid? _editingId;

    private readonly Dictionary<Guid, string> _categoryNames = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOwnStock), nameof(IsDish))]
    public partial OptionItem? Kind { get; set; }

    [ObservableProperty]
    public partial string? Code { get; set; }

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Description { get; set; }

    [ObservableProperty]
    public partial OptionItem? Category { get; set; }

    [ObservableProperty]
    public partial string? Brand { get; set; }

    [ObservableProperty]
    public partial OptionItem? BaseUnit { get; set; }

    [ObservableProperty]
    public partial OptionItem? SaleUnit { get; set; }

    [ObservableProperty]
    public partial OptionItem? PurchaseUnit { get; set; }

    [ObservableProperty]
    public partial double SalePrice { get; set; }

    [ObservableProperty]
    public partial bool PriceIncludesTax { get; set; } = true;

    [ObservableProperty]
    public partial double CostPrice { get; set; }

    [ObservableProperty]
    public partial bool ShowOnPos { get; set; } = true;

    [ObservableProperty]
    public partial string? PosColor { get; set; }

    [ObservableProperty]
    public partial bool TrackStock { get; set; } = true;

    [ObservableProperty]
    public partial bool AllowNegative { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLot), nameof(IsSerial))]
    public partial OptionItem? Tracking { get; set; }

    [ObservableProperty]
    public partial OptionItem? LotPolicy { get; set; }

    [ObservableProperty]
    public partial double? ExpiryAlertDays { get; set; }

    [ObservableProperty]
    public partial OptionItem? SerialKind { get; set; }

    [ObservableProperty]
    public partial double? WarrantyDays { get; set; }

    [ObservableProperty]
    public partial OptionItem? Zone { get; set; }

    [ObservableProperty]
    public partial double? PrepMinutes { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; } = true;

    /// <summary>The Hub's cap on one label run.</summary>
    private const int MaxLabels = 500;

    /// <summary>Labels per product (or per variant, for a product with variants).</summary>
    [ObservableProperty]
    public partial double LabelCopies { get; set; } = 1;

    /// <summary>Stock items and ingredients keep stock; kits, dishes and services don't.</summary>
    public bool HasOwnStock => Kind?.Value is 0 or 2;

    public bool IsDish => Kind?.Value is 3 or 4;

    public bool IsLot => Tracking?.Value == 1;

    public bool IsSerial => Tracking?.Value == 2;

    public void OnActivated()
    {
        OnPropertyChanged(nameof(CanManage));
        KindFilter ??= KindFilters[0];
        LoadCommand.Execute(null);
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            Units.Clear();
            (await api.GetAsync<List<UnitDto>>(InventoryApi.Units).ConfigureAwait(true) ?? []).Where(u => u.IsActive).ToList().ForEach(Units.Add);
            UnitOptions.Clear();
            UnitOptions.Add(OptionItem.None());
            foreach (var u in Units)
            {
                UnitOptions.Add(new OptionItem(u.Id, $"{u.Name} ({u.Symbol})"));
            }

            CategoryOptions.Clear();
            CategoryOptions.Add(OptionItem.None());
            var keepCategory = CategoryFilter?.Id;
            CategoryFilters.Clear();
            CategoryFilters.Add(new OptionItem(null, "Products_AllCategories"));
            foreach (var c in (await api.GetAsync<List<CategoryDto>>(InventoryApi.Categories).ConfigureAwait(true) ?? []).Where(c => c.IsActive))
            {
                CategoryOptions.Add(new OptionItem(c.Id, c.Path));
                CategoryFilters.Add(new OptionItem(c.Id, c.Path));
                _categoryNames[c.Id] = c.Name;
            }

            CategoryFilter = CategoryFilters.FirstOrDefault(c => c.Id == keepCategory) ?? CategoryFilters[0];

            Taxes.Clear();
            foreach (var t in (await api.GetAsync<List<TaxDto>>(SettingsApi.Taxes).ConfigureAwait(true) ?? []).Where(t => t.IsActive))
            {
                Taxes.Add(new TaxChoice(t.Id, $"{t.Name} ({t.RatePercent:0.##} %)"));
            }

            await SearchProductsAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task SearchProductsAsync()
    {
        var query = $"?includeInactive={IncludeInactive.ToString().ToLowerInvariant()}";
        if (!string.IsNullOrWhiteSpace(Search))
        {
            query += "&q=" + Uri.EscapeDataString(Search.Trim());
        }

        if (KindFilter is { Value: >= 0 } kind)
        {
            query += "&kind=" + kind.Value;
        }

        try
        {
            var keep = Selected?.Id;
            Products.ReplaceAll(await api.GetAsync<List<ProductSummary>>(InventoryApi.Products + query).ConfigureAwait(true));
            if (keep is { } id && Products.FirstOrDefault(p => p.Id == id) is { } again)
            {
                Selected = again;
            }

            BuildRows();
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    /// <summary>Fills the full-width list from the loaded products (category filter, tax names, kind and stock texts).</summary>
    private void BuildRows()
    {
        var t = LocalizationManager.Instance;
        var category = CategoryFilter?.Id is { } c ? _categoryNames.GetValueOrDefault(c) : null;
        var taxNames = Taxes.ToDictionary(x => x.Id, x => x.Label);
        var rows = Products.Where(p => category is null || p.Category == category)
            .Select(p => new ProductRow(p,
                string.Join(", ", (p.TaxCodeIds ?? []).Select(id => taxNames.GetValueOrDefault(id) ?? "?")),
                t["ProductKind_" + p.Kind],
                p.TrackStock ? p.OnHand.ToString("0.###", t.Culture) : "—",
                p.ShowOnPos ? t["Common_Yes"] : t["Common_No"],
                p.TrackStock ? t["Common_Yes"] : t["Common_No"],
                p.IsActive ? t["Products_Active"] : t["Products_InactiveOne"]))
            .ToList();
        Rows.ReplaceAll(rows);
        ListSummary = string.Format(t.Culture, t["Products_Count"], rows.Count);
    }

    partial void OnCategoryFilterChanged(OptionItem? value) => BuildRows();

    /// <summary>Opens the product window on this row.</summary>
    [RelayCommand]
    private async Task EditAsync(ProductRow? row)
    {
        if (row is null)
        {
            return;
        }

        _editingId = null;
        await OpenAsync(row.Product.Id).ConfigureAwait(true);
        if (HasForm)
        {
            EditorRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The product window was closed: forget the open product.</summary>
    public void CloseEditor()
    {
        HasForm = false;
        _editingId = null;
        Selected = null;
        Message = null;
        Composition.Clear();
    }

    partial void OnIncludeInactiveChanged(bool value) => SearchProductsCommand.Execute(null);

    partial void OnKindFilterChanged(OptionItem? value) => SearchProductsCommand.Execute(null);

    partial void OnSelectedChanged(ProductSummary? value)
    {
        if (value is not null && value.Id != _editingId)
        {
            _ = OpenAsync(value.Id);
        }
    }

    private async Task OpenAsync(Guid id)
    {
        try
        {
            var p = await api.GetAsync<ProductDto>(InventoryApi.Product(id)).ConfigureAwait(true);
            if (p is null)
            {
                return;
            }

            _editingId = p.Id;
            Kind = Kinds.First(k => k.Value == p.Kind);
            (Code, Name, Description, Brand) = (p.Code, p.Name, p.Description, p.Brand);
            Category = CategoryOptions.FirstOrDefault(c => c.Id == p.CategoryId) ?? CategoryOptions[0];
            BaseUnit = UnitOptions.FirstOrDefault(u => u.Id == p.BaseUnitId);
            SaleUnit = UnitOptions.FirstOrDefault(u => u.Id == p.SaleUnitId) ?? UnitOptions[0];
            PurchaseUnit = UnitOptions.FirstOrDefault(u => u.Id == p.PurchaseUnitId) ?? UnitOptions[0];
            (SalePrice, PriceIncludesTax, CostPrice) = ((double)p.SalePrice, p.PriceIncludesTax, (double)p.CostPrice);
            foreach (var t in Taxes)
            {
                t.IsSelected = p.TaxCodeIds.Contains(t.Id);
            }

            (ShowOnPos, PosColor, TrackStock, AllowNegative) = (p.ShowOnPos, p.PosColor, p.TrackStock, p.AllowNegative);
            Tracking = Trackings.First(t => t.Value == p.Tracking);
            LotPolicy = LotPolicies.First(l => l.Value == p.LotPolicy);
            SerialKind = SerialKinds.First(s => s.Value == p.SerialKind);
            (ExpiryAlertDays, WarrantyDays, PrepMinutes) = (p.ExpiryAlertDays, p.WarrantyDays, p.PrepMinutes);
            Zone = Zones.First(z => z.Value == p.ProductionZone);
            IsActive = p.IsActive;
            Barcodes.Clear();
            foreach (var b in p.Barcodes)
            {
                Barcodes.Add(new BarcodeRow(UnitOptions) { Value = b.Value, Unit = UnitOptions.FirstOrDefault(u => u.Id == b.UnitId), Qty = (double)b.QtyPerUnit });
            }

            HasForm = true;
            Message = null;
            await Composition.LoadAsync(p.Id, p.Kind, p.BaseUnitId, UnitOptions).ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void AddProduct()
    {
        _editingId = null;
        Selected = null;
        Kind = Kinds[0];
        (Code, Name, Description, Brand, PosColor) = (null, string.Empty, null, null, null);
        Category = CategoryOptions.FirstOrDefault();
        BaseUnit = UnitOptions.FirstOrDefault(u => u.Id is not null);
        SaleUnit = UnitOptions[0];
        PurchaseUnit = UnitOptions[0];
        (SalePrice, PriceIncludesTax, CostPrice) = (0, true, 0);
        foreach (var t in Taxes)
        {
            t.IsSelected = Taxes.Count == 1 || t.Label.Contains("16", StringComparison.Ordinal);
        }

        (ShowOnPos, TrackStock, AllowNegative, IsActive) = (true, true, false, true);
        Tracking = Trackings[0];
        LotPolicy = LotPolicies[0];
        SerialKind = SerialKinds[0];
        (ExpiryAlertDays, WarrantyDays, PrepMinutes) = (null, null, null);
        Zone = Zones[0];
        Barcodes.Clear();
        Composition.Clear();
        Composition.Kind = Kinds[0].Value;
        HasForm = true;
        Message = null;
        EditorRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void AddBarcode() => Barcodes.Add(new BarcodeRow(UnitOptions) { Unit = BaseUnit, Qty = 1 });

    [RelayCommand]
    private void RemoveBarcode(BarcodeRow? row)
    {
        if (row is not null)
        {
            Barcodes.Remove(row);
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var t = LocalizationManager.Instance;
        if (BaseUnit?.Id is not { } baseUnit || Kind is null)
        {
            Show(t["Inv_Err_product_unit"], error: true);
            return;
        }

        var request = new SaveProductRequest(
            Kind.Value, Code, Name, Description, Category?.Id, Brand, baseUnit, SaleUnit?.Id, PurchaseUnit?.Id,
            (decimal)SalePrice, PriceIncludesTax, (decimal)CostPrice, Taxes.Where(x => x.IsSelected).Select(x => x.Id).ToList(),
            ShowOnPos, PosColor, TrackStock, AllowNegative, Tracking?.Value ?? 0, LotPolicy?.Value ?? 0, (int?)ExpiryAlertDays,
            SerialKind?.Value ?? 0, (int?)WarrantyDays, Zone?.Value ?? 0, (int?)PrepMinutes, IsActive,
            Barcodes.Where(b => !string.IsNullOrWhiteSpace(b.Value))
                .Select(b => new BarcodeDto(null, b.Value!.Trim(), b.Unit?.Id ?? baseUnit, (decimal)b.Qty)).ToList());
        var isNew = _editingId is null;
        try
        {
            var result = await api.SendJsonAsync<InventoryResult>(isNew ? HttpMethod.Post : HttpMethod.Put,
                isNew ? InventoryApi.Products : InventoryApi.Product(_editingId!.Value), request).ConfigureAwait(true);
            if (result is { Success: true, Id: { } id })
            {
                _editingId = null;
                await SearchProductsAsync().ConfigureAwait(true);
                Selected = Products.FirstOrDefault(p => p.Id == id);
                if (Selected is null)
                {
                    await OpenAsync(id).ConfigureAwait(true);
                }

                Show(t["Users_Saved"], error: false);
                return;
            }

            var text = t["Inv_Err_" + (result?.ErrorCode ?? "failed").Replace('.', '_')];
            Show(text.StartsWith('[') ? result?.ErrorMessage ?? t["Common_Error"] : text, error: true);
        }
        catch (HttpRequestException)
        {
            Show(t["Server_Unreachable"], error: true);
        }
    }

    /// <summary>Labels of the open product; one set per active variant when it has variants.</summary>
    [RelayCommand]
    private async Task PrintLabelsAsync()
    {
        if (_editingId is not { } id)
        {
            return;
        }

        var copies = Math.Clamp((int)LabelCopies, 1, 500);
        var variants = Composition.Variants.Where(v => v.IsActive).ToList();
        var lines = variants.Count > 0
            ? variants.Select(v => new LabelLine(id, v.Id, copies)).ToList()
            : [new LabelLine(id, null, copies)];
        if (lines.Sum(l => l.Copies) > MaxLabels)
        {
            Show(string.Format(LocalizationManager.Instance.Culture, LocalizationManager.Instance["Print_TooManyLabels"], MaxLabels), error: true);
            return;
        }

        if (await Printing.DocumentPreview.ShowAsync(api, InventoryPrintApi.Labels, new PrintLabelsRequest(lines), "Print_Labels", PrintSlots.Labels)
                .ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    /// <summary>Shows the outcome of a save (null = server unreachable).</summary>
    private void Report(InventoryResult? result)
    {
        var t = LocalizationManager.Instance;
        if (result is null)
        {
            Show(t["Server_Unreachable"], error: true);
        }
        else if (result.Success)
        {
            Show(t["Users_Saved"], error: false);
        }
        else
        {
            var text = t["Inv_Err_" + (result.ErrorCode ?? "failed").Replace('.', '_')];
            Show(text.StartsWith('[') ? result.ErrorMessage ?? t["Common_Error"] : text, error: true);
        }
    }

    private void Show(string text, bool error)
    {
        Message = text;
        MessageIsError = error;
    }
}

/// <summary>A tax with a checkbox on the product form.</summary>
public sealed partial class TaxChoice(Guid id, string label) : ObservableObject
{
    public Guid Id { get; } = id;

    public string Label { get; } = label;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>An editable barcode row: value, unit, base units per scan.</summary>
public sealed partial class BarcodeRow(IReadOnlyList<OptionItem> units) : ObservableObject
{
    public IReadOnlyList<OptionItem> Units { get; } = units.Where(u => u.Id is not null).ToList();

    [ObservableProperty]
    public partial string? Value { get; set; }

    [ObservableProperty]
    public partial OptionItem? Unit { get; set; }

    [ObservableProperty]
    public partial double Qty { get; set; } = 1;
}

public partial class ProductsView
{
    private ProductEditorWindow? _editor;

    public ProductsView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is ProductsViewModel old)
            {
                old.EditorRequested -= OnEditorRequested;
            }

            if (e.NewValue is ProductsViewModel vm)
            {
                vm.EditorRequested += OnEditorRequested;
            }
        };
        Unloaded += (_, _) => _editor?.Close();
    }

    /// <summary>One product window at a time; a second request brings it to the front with the new product.</summary>
    private void OnEditorRequested(object? sender, EventArgs e)
    {
        if (_editor is { IsLoaded: true })
        {
            _editor.Activate();
            return;
        }

        _editor = new ProductEditorWindow { DataContext = DataContext, Owner = System.Windows.Window.GetWindow(this) };
        _editor.Closed += (_, _) =>
        {
            (DataContext as ProductsViewModel)?.CloseEditor();
            _editor = null;
        };
        _editor.Show();
    }

    private void OnRowDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Grid.SelectedItem is ProductRow row && DataContext is ProductsViewModel vm)
        {
            vm.EditCommand.Execute(row);
        }
    }
}

public partial class ProductEditorWindow
{
    public ProductEditorWindow() => InitializeComponent();

    private void OnClose(object sender, System.Windows.RoutedEventArgs e) => Close();

    /// <summary>The form is one long page: the wheel always scrolls it, even over a list or grid inside it.</summary>
    private void OnBodyWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        Body.ScrollToVerticalOffset(Body.VerticalOffset - e.Delta);
        e.Handled = true;
    }
}

/// <summary>One row of the products list: the summary plus its display texts.</summary>
public sealed record ProductRow(ProductSummary Product, string Taxes, string Kind, string OnHand, string ShowOnPos, string TrackStock, string Status);
