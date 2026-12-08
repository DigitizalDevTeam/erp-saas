using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Approvals;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Printing;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;
using ErpPos.Inventory.Contracts;
using ErpPos.Sales.Contracts;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Retail POS (PHASE-02 part 2), laid out like erp-saas: product grid with category tabs and search
/// on the left, cart with customer and totals on the right, payment in a panel on top. Barcode
/// scanners type into the search box and press Enter; weighed items use EAN-13 "2" barcodes. The
/// server prices and validates every sale; the cart shows the same prices beforehand.
/// </summary>
public sealed partial class PosViewModel(IdentityApi api, ApprovalPrompt approvals, DocumentPrinter printer, RestaurantViewModel restaurant, LiveConnection live) : ObservableObject, IPageActivated
{
    /// <summary>The restaurant screen (tables, kitchen), shown in restaurant mode.</summary>
    public RestaurantViewModel Restaurant { get; } = restaurant;

    /// <summary>Restaurant mode, unless a shift panel (open / close shift, cash moves, end of day) has to be shown.</summary>
    public bool ShowRestaurant => Mode?.Value == 1 && !(NeedsShift || IsShowingShift || IsCashMove || IsClosingShift || IsShowingDay);

    public bool ShowRetail => !ShowRestaurant;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e?.PropertyName is nameof(NoPanel) or nameof(Mode))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowRestaurant)));
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowRetail)));
        }
    }

    private PosCatalogDto _catalog = new([], []);
    private TillDto? _till;
    private Guid? _orderWarehouse;
    private TaskCompletionSource<WarehouseAvailability?>? _warehousePick;
    private readonly Dictionary<string, (PosProductDto Product, PosVariantDto? Variant, decimal Qty)> _barcodes = new(StringComparer.Ordinal);

    public ObservableCollection<OptionItem> Categories { get; } = [];

    public ObservableCollection<PosTile> Tiles { get; } = [];

    public ObservableCollection<CartLine> Cart { get; } = [];

    public ObservableCollection<CustomerDto> Customers { get; } = [];

    public ObservableCollection<PaymentMethodDto> Methods { get; } = [];

    public ObservableCollection<PaymentRow> Payments { get; } = [];

    /// <summary>Carts put aside to serve the next customer (park / recall).</summary>
    public ObservableCollection<ParkedCart> Parked { get; } = [];

    public ObservableCollection<PosSaleSummary> RecentSales { get; } = [];

    public ObservableCollection<ReturnRow> ReturnLines { get; } = [];

    public IReadOnlyList<OptionItem> DocumentTypes { get; } =
        [new(null, "PosDoc_0", 0), new(null, "PosDoc_1", 1), new(null, "PosDoc_2", 2)];

    public string UserName => api.Session?.DisplayName ?? string.Empty;

    public string UserInitials => string.Concat(UserName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => p[0]));

    [ObservableProperty]
    public partial string Clock { get; set; } = string.Empty;

    private System.Windows.Threading.DispatcherTimer? _clock;

    /// <summary>Retail / restaurant, offered when the till's branch does both.</summary>
    public ObservableCollection<OptionItem> Modes { get; } = [];

    [ObservableProperty]
    public partial OptionItem? Mode { get; set; }

    [ObservableProperty]
    public partial bool HasModes { get; set; }

    /// <summary>Mode asked for by the menu (0 retail, 1 restaurant), applied when the modes are loaded.</summary>
    public int? PreferredMode { get; set; }

    /// <summary>Switches to a mode when this branch has it (menu "POS" / "Restaurant POS" with the window already open).</summary>
    public void UseMode(int mode)
    {
        if (Modes.FirstOrDefault(m => m.Value == mode) is { } m)
        {
            Mode = m;
        }
    }

    /// <summary>Shown while the restaurant POS (tables, kitchen) isn't built yet (PHASE-05).</summary>
    [ObservableProperty]
    public partial string? ModeNote { get; set; }

    partial void OnModeChanged(OptionItem? value)
    {
        ModeNote = null;
        if (value?.Value == 1)
        {
            _ = Restaurant.ActivateAsync();
        }
        else
        {
            Restaurant.Deactivate();
        }
    }

    [ObservableProperty]
    public partial string TillName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial OptionItem? SelectedCategory { get; set; }

    /// <summary>Second bar (ERP SaaS): subcategories of the chosen category, shown only when it has some.</summary>
    public ObservableCollection<OptionItem> Subcategories { get; } = [];

    [ObservableProperty]
    public partial OptionItem? Subcategory { get; set; }

    public bool HasSubcategories => Subcategories.Count > 0;

    [ObservableProperty]
    public partial string? Search { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCashSale), nameof(IsCreditSale), nameof(IsInternal), nameof(PayLabel))]
    public partial OptionItem? DocumentType { get; set; }

    [ObservableProperty]
    public partial CustomerDto? Customer { get; set; }

    [ObservableProperty]
    public partial string? CustomerInfo { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Total))]
    public partial double CartDiscount { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    /// <summary>Last finished sale (shown above the cart: number and change).</summary>
    [ObservableProperty]
    public partial string? LastSale { get; set; }

    public bool IsCashSale => DocumentType?.Value is null or 0;

    public bool IsCreditSale => DocumentType?.Value == 1;

    public bool IsInternal => DocumentType?.Value == 2;

    public string PayLabel => LocalizationManager.Instance[IsCashSale ? "Pos_Pay" : "Pos_Finish"];

    public bool CanVoid => api.PermissionLevel(SalesPermissions.Void) != PermissionMode.None;

    public bool CanRefund => api.PermissionLevel(SalesPermissions.Refund) != PermissionMode.None;

    // ---- totals (shown; the server computes the final amounts the same way) --------------------

    public int ItemCount => (int)Cart.Sum(l => l.Qty);

    public decimal Subtotal => Cart.Sum(l => l.Amount);

    public decimal Total => Math.Max(0, Subtotal - (decimal)CartDiscount);

    public string TotalText => Money(Total);

    private void TotalsChanged()
    {
        OnPropertyChanged(nameof(Subtotal));
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(ItemCount));
        OnPropertyChanged(nameof(Due));
        OnPropertyChanged(nameof(PaidText));
        OnPropertyChanged(nameof(RemainingText));
    }

    public static string Money(decimal v) => v.ToString("N2", LocalizationManager.Instance.Culture);

    // ---- loading ------------------------------------------------------------------------------

    public void OnActivated()
    {
        OnPropertyChanged(nameof(UserName));
        _ = live.EnsureStartedAsync();
        live.Changed -= OnLiveChanged;
        live.Changed += OnLiveChanged;
        OnPropertyChanged(nameof(UserInitials));
        if (_clock is null)
        {
            _clock = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _clock.Tick += (_, _) => Clock = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
            _clock.Start();
        }

        Clock = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
        OnPropertyChanged(nameof(CanVoid));
        OnPropertyChanged(nameof(CanRefund));
        DocumentType ??= DocumentTypes[0];
        LoadCommand.Execute(null);
    }

    /// <summary>The catalogue again (stock on the cards), keeping the screen as it is.</summary>
    private async Task RefreshCardsAsync()
    {
        try
        {
            _catalog = await api.GetAsync<PosCatalogDto>(SalesApi.Catalog).ConfigureAwait(true) ?? _catalog;
            FilterTiles();
        }
        catch (HttpRequestException)
        {
            // Offline: the cards keep their last figures.
        }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var till = await api.GetAsync<TillDto>(SalesApi.MyTill).ConfigureAwait(true);
            _till = till;
            TillName = till is null ? string.Empty : $"{LocalizationManager.Instance["Pos_Till"]} {till.Code} · {till.Name}";
            await LoadModesAsync(till).ConfigureAwait(true);
            await LoadShiftAsync().ConfigureAwait(true);
            if (till is { WarehouseId: null })
            {
                Show(LocalizationManager.Instance["Pos_NoWarehouse"], error: true);
            }

            Methods.ReplaceAll((await api.GetAsync<List<PaymentMethodDto>>(SalesApi.PaymentMethods).ConfigureAwait(true) ?? []).Where(m => m.Kind != 4));
            _catalog = await api.GetAsync<PosCatalogDto>(SalesApi.Catalog).ConfigureAwait(true) ?? new([], []);
            _barcodes.Clear();
            foreach (var p in _catalog.Products)
            {
                foreach (var b in p.Barcodes)
                {
                    _barcodes[b.Value] = (p, p.Variants.FirstOrDefault(v => v.Id == b.VariantId), b.Qty);
                }
            }

            var keep = SelectedCategory?.Id;
            Categories.ReplaceAll(PosCategories.TopLevel(_catalog));
            SelectedCategory = Categories.FirstOrDefault(c => c.Id == keep) ?? Categories[0];
            OnSelectedCategoryChanged(SelectedCategory); // same value after a reload: refresh its subcategories anyway
            await LoadCustomersAsync().ConfigureAwait(true);
            FilterTiles();
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    /// <summary>The branch decides the POS type: retail, restaurant, or both (a switch on the top bar).</summary>
    private async Task LoadModesAsync(TillDto? till)
    {
        var branches = await api.GetAsync<List<BranchSummary>>(SettingsRoutes.Branches).ConfigureAwait(true) ?? [];
        var branch = branches.FirstOrDefault(b => b.Id == till?.BranchId);
        var retail = branch?.IsRetail ?? true;
        var restaurant = branch?.IsRestaurant ?? false;
        if (PreferredMode == 1 && !restaurant && branch is not null)
        {
            restaurant = await OfferRestaurantAsync(branch).ConfigureAwait(true);
            retail = retail || !restaurant;
        }

        Modes.Clear();
        if (retail || !restaurant)
        {
            Modes.Add(new OptionItem(null, "Pos_ModeRetail", 0));
        }

        if (restaurant)
        {
            Modes.Add(new OptionItem(null, "Pos_ModeRestaurant", 1));
        }

        HasModes = Modes.Count > 1;
        if (PreferredMode == 1 && !restaurant && branch is null)
        {
            // "Restaurant POS" on a branch that is not a restaurant: say why the retail POS opens.
            Show(LocalizationManager.Instance["Pos_NoRestaurantBranch"], error: true);
        }

        Mode = Modes.FirstOrDefault(m => m.Value == (PreferredMode ?? Mode?.Value)) ?? Modes[0];
        PreferredMode = null;
    }

    /// <summary>
    /// "Restaurant POS" was chosen on a branch that isn't a restaurant: an admin turns it on here in one
    /// click (no trip to Settings → Branches); anyone else is told to ask a manager.
    /// </summary>
    private async Task<bool> OfferRestaurantAsync(BranchSummary branch)
    {
        var t = LocalizationManager.Instance;
        if (!api.Can("settings.manage"))
        {
            Show(t["Pos_NoRestaurantBranch"], error: true);
            return false;
        }

        if (System.Windows.MessageBox.Show(string.Format(System.Globalization.CultureInfo.CurrentCulture, t["Pos_TurnOnRestaurant"], branch.Name),
                t["Pos_ModeRestaurant"], System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.Yes)
        {
            Show(t["Pos_NoRestaurantBranch"], error: true);
            return false;
        }

        var full = (await api.GetAsync<List<BranchDto>>(SettingsApi.AllBranches).ConfigureAwait(true) ?? []).FirstOrDefault(b => b.Id == branch.Id);
        if (full is null)
        {
            return false;
        }

        var saved = await api.SendJsonAsync<SettingsResult>(HttpMethod.Put, $"{SettingsApi.AllBranches}/{full.Id}",
            new SaveBranchRequest(full.Code, full.Name, full.Address, full.TimeZoneId, full.IsRetail, true, full.IsActive)).ConfigureAwait(true);
        if (saved is not { Success: true })
        {
            Show(saved?.ErrorMessage ?? t["Common_Error"], error: true);
            return false;
        }

        return true;
    }

    private async Task LoadCustomersAsync()
    {
        var keep = Customer?.Id;
        Customers.ReplaceAll(await api.GetAsync<List<CustomerDto>>(SalesApi.Customers).ConfigureAwait(true));
        Customer = Customers.FirstOrDefault(c => c.Id == keep) ?? Customers.FirstOrDefault(c => c.IsWalkIn);
    }

    partial void OnSelectedCategoryChanged(OptionItem? value)
    {
        var keep = Subcategory?.Id;
        Subcategories.ReplaceAll(PosCategories.Children(_catalog, value?.Id));
        Subcategory = Subcategories.FirstOrDefault(c => c.Id == keep) ?? Subcategories.FirstOrDefault();
        OnPropertyChanged(nameof(HasSubcategories));
        FilterTiles();
    }

    partial void OnSubcategoryChanged(OptionItem? value) => FilterTiles();

    partial void OnSearchChanged(string? value) => FilterTiles();

    private void FilterTiles()
    {
        var s = Search?.Trim();
        IEnumerable<PosProductDto> list = _catalog.Products;
        if (PosCategories.WithDescendants(_catalog, Subcategory?.Id ?? SelectedCategory?.Id) is { } ids && string.IsNullOrEmpty(s))
        {
            list = list.Where(p => p.CategoryId is { } pc && ids.Contains(pc));
        }

        if (!string.IsNullOrEmpty(s))
        {
            list = list.Where(p => p.Name.Contains(s, StringComparison.CurrentCultureIgnoreCase) || p.Code.Contains(s, StringComparison.OrdinalIgnoreCase)
                || p.Barcodes.Any(b => b.Value == s));
        }

        Tiles.ReplaceAll(list.Take(200).Select(p => new PosTile(p, Money(p.Variants.Count > 0 ? p.Variants.Min(v => v.Price) : p.Price))));
    }

    // ---- adding products ----------------------------------------------------------------------

    /// <summary>Enter in the search box: a barcode (also weighed EAN-13 "2…"), else the only match.</summary>
    [RelayCommand]
    private async Task ScanAsync()
    {
        var code = Search?.Trim();
        if (string.IsNullOrEmpty(code))
        {
            return;
        }

        if (_barcodes.TryGetValue(code, out var hit))
        {
            Search = null;
            await AddAsync(hit.Product, hit.Variant, hit.Qty, null).ConfigureAwait(true);
            return;
        }

        // Scale label: 2 + 6-digit item code + 5-digit weight in grams + check digit (PLAN decision 15).
        if (code.Length == 13 && code[0] == '2' && code.All(char.IsAsciiDigit) && _barcodes.TryGetValue(code[..7], out var weighed))
        {
            Search = null;
            var grams = int.Parse(code.AsSpan(7, 5), NumberStyles.None, CultureInfo.InvariantCulture);
            await AddAsync(weighed.Product, weighed.Variant, grams / 1000m, null).ConfigureAwait(true);
            return;
        }

        if (Tiles.Count == 1)
        {
            Search = null;
            await TapAsync(Tiles[0]).ConfigureAwait(true);
            return;
        }

        Show(string.Format(LocalizationManager.Instance.Culture, LocalizationManager.Instance["Pos_NotFound"], code), error: true);
    }

    [RelayCommand]
    private async Task TapAsync(PosTile? tile)
    {
        if (tile is null)
        {
            return;
        }

        if (tile.Product.Variants.Count > 0 || tile.Product.HasOptions)
        {
            await OpenPickerAsync(tile.Product).ConfigureAwait(true);
            return;
        }

        await AddAsync(tile.Product, null, 1, null).ConfigureAwait(true);
    }

    private async Task AddAsync(PosProductDto product, PosVariantDto? variant, decimal qty, IReadOnlyList<ChosenOption>? options, string? optionsText = null)
    {
        Message = null;
        var source = await SourceWarehouseAsync(product, variant, qty, options).ConfigureAwait(true);
        if (source is null)
        {
            return; // cancelled in the warehouse picker
        }

        var (warehouseId, warehouseName) = source.Value;
        var same = options is null
            ? Cart.FirstOrDefault(l => l.ProductId == product.Id && l.VariantId == variant?.Id && l.Options is null && l.WarehouseId == warehouseId)
            : null;
        if (same is not null)
        {
            same.Qty += qty;
            TotalsChanged();
            return;
        }

        var line = new CartLine(product.Id, variant?.Id, variant is null ? product.Name : $"{product.Name} · {variant.Label}", options, optionsText,
            TotalsChanged) { Qty = qty, UnitPrice = variant?.Price ?? product.Price, PriceIncludesTax = product.PriceIncludesTax, WarehouseId = warehouseId, WarehouseName = warehouseName };
        Cart.Add(line);
        await RequoteAsync([line]).ConfigureAwait(true);
        TotalsChanged();
    }

    /// <summary>Prices from the server: branch price, the customer's price level, options.</summary>
    private async Task RequoteAsync(IReadOnlyList<CartLine> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        try
        {
            var quoted = await api.SendJsonAsync<List<QuotedLine>>(HttpMethod.Post, SalesApi.Quote,
                new QuoteRequest(Customer?.Id, null, lines.Select(l => new PosLineRequest(l.ProductId, l.VariantId, l.Qty, l.Options)).ToList())).ConfigureAwait(true);
            for (var i = 0; i < lines.Count && quoted is not null && i < quoted.Count; i++)
            {
                (lines[i].UnitPrice, lines[i].PriceIncludesTax, lines[i].TaxRate) = (quoted[i].UnitPrice, quoted[i].PriceIncludesTax, quoted[i].TaxRatePercent);
            }
        }
        catch (HttpRequestException)
        {
            // Offline: keep the catalogue price (the server prices it again when it is sent).
        }
    }

    partial void OnCustomerChanged(CustomerDto? value)
    {
        CustomerInfo = null;
        _ = RequoteAsync(Cart.ToList()).ContinueWith(_ => TotalsChanged(), TaskScheduler.FromCurrentSynchronizationContext());
        if (value is { IsWalkIn: false })
        {
            _ = LoadBalanceAsync(value);
        }
    }

    private async Task LoadBalanceAsync(CustomerDto c)
    {
        try
        {
            var b = await api.GetAsync<CustomerBalanceDto>(SalesApi.CustomerBalance(c.Id)).ConfigureAwait(true);
            if (b is not null && Customer?.Id == c.Id)
            {
                var t = LocalizationManager.Instance;
                CustomerInfo = string.Format(t.Culture, t["Pos_CustomerBalance"], Money(b.Outstanding), b.CreditLimit > 0 ? Money(b.CreditLimit) : "—")
                    + (b.Overdue > 0 ? "  ·  " + string.Format(t.Culture, t["Pos_Overdue"], Money(b.Overdue)) : string.Empty);
            }
        }
        catch (HttpRequestException)
        {
        }
    }

    [RelayCommand]
    private void Increase(CartLine? line)
    {
        if (line is not null)
        {
            line.Qty += 1;
            Message = null;
        }
    }

    [RelayCommand]
    private void Decrease(CartLine? line)
    {
        if (line is null)
        {
            return;
        }

        if (line.Qty > 1)
        {
            line.Qty -= 1;
        }
        else
        {
            Cart.Remove(line);
            TotalsChanged();
        }
    }

    [RelayCommand]
    private void RemoveLine(CartLine? line)
    {
        if (line is not null)
        {
            Cart.Remove(line);
            TotalsChanged();
        }
    }

    [RelayCommand]
    private void ClearCart()
    {
        Cart.Clear();
        _stockApprovals.Clear();
        _orderWarehouse = null;
        CartDiscount = 0;
        Customer = Customers.FirstOrDefault(c => c.IsWalkIn);
        DocumentType = DocumentTypes[0];
        ClosePayment();
        TotalsChanged();
    }

    // ---- warehouse a line is sold from (PRODUCTS-INVENTORY §3.7) -------------------------------

    /// <summary>
    /// Which warehouse the line is sold from. The Hub checks every candidate with the same resolver as the
    /// real deduction (options, kits, recipes). If the first candidate or the order's warehouse has enough,
    /// the line goes straight in; otherwise the picker opens. Returns null when the cashier cancels;
    /// a null warehouse id means "the till's warehouse".
    /// </summary>
    /// <summary>Manager approvals given while adding (selling below zero), sent with the sale.</summary>
    private readonly List<ApprovalRef> _stockApprovals = [];

    private async Task<(Guid? Id, string? Name)?> SourceWarehouseAsync(PosProductDto product, PosVariantDto? variant, decimal qty, IReadOnlyList<ChosenOption>? options)
    {
        (Guid? Id, string? Name) fallback = (_orderWarehouse, _orderWarehouse is null ? null : Cart.FirstOrDefault(l => l.WarehouseId == _orderWarehouse)?.WarehouseName);
        if (product.Kind == 1 || _till is null)
        {
            return (null, null); // services have no stock
        }

        List<WarehouseAvailability>? list;
        var inCart = Cart.Where(l => l.ProductId == product.Id && l.VariantId == variant?.Id && l.Options is null).Sum(l => l.Qty);
        try
        {
            list = await api.SendJsonAsync<List<WarehouseAvailability>>(HttpMethod.Post, CompositionApi.Availability,
                new AvailabilityRequest(new SaleLineRequest(product.Id, variant?.Id, inCart + qty, options), null, _till.BranchId,
                    _orderWarehouse ?? _till.WarehouseId)).ConfigureAwait(true);
        }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException)
        {
            return fallback; // no answer: sell from the default; the server checks again when the sale is sent
        }

        if (list is not { Count: > 0 })
        {
            return fallback;
        }

        var preferredRow = list.FirstOrDefault(w => w.WarehouseId == (_orderWarehouse ?? _till.WarehouseId));
        var pick = list[0].Sufficient ? list[0] : preferredRow is { Sufficient: true } ? preferredRow : await PickWarehouseAsync(product, list).ConfigureAwait(true);
        if (pick is null)
        {
            return null;
        }

        // Not enough there: same gate as ERP SaaS (allowed negative / out of stock / manager now).
        var (outcome, approval) = await PosStockGate.CheckAsync(approvals, product, pick, inCart + qty).ConfigureAwait(true);
        if (outcome != PosStockGate.Outcome.Proceed)
        {
            if (outcome == PosStockGate.Outcome.OutOfStock)
            {
                Show(LocalizationManager.Instance["Pos_OutOfStock"], error: true);
            }

            return null;
        }

        if (approval is not null)
        {
            _stockApprovals.Add(approval);
        }

        return pick.WarehouseId == _till.WarehouseId ? (null, null) : (pick.WarehouseId, pick.Warehouse);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoPanel))]
    public partial bool IsPickingWarehouse { get; set; }

    [ObservableProperty]
    public partial string? WarehousePickTitle { get; set; }

    [ObservableProperty]
    public partial bool NoWarehouseEnough { get; set; }

    [ObservableProperty]
    public partial bool UseForOrder { get; set; }

    public ObservableCollection<PickWarehouse> WarehouseChoices { get; } = [];

    private Task<WarehouseAvailability?> PickWarehouseAsync(PosProductDto product, IReadOnlyList<WarehouseAvailability> list)
    {
        var t = LocalizationManager.Instance;
        WarehouseChoices.ReplaceAll(list.Select(w => new PickWarehouse(w,
            w.SellableQty is { } q ? string.Format(t.Culture, t["Pos_WhAvailable"], q.ToString("0.###", t.Culture)) : t["Pos_WhNoLimit"],
            w.Sufficient ? t["Pos_WhEnough"]
                : w.LimitingProduct is { } lp ? string.Format(t.Culture, t["Pos_WhShortOf"], lp, (w.LimitingHave ?? 0).ToString("0.###", t.Culture),
                    (w.LimitingNeed ?? 0).ToString("0.###", t.Culture), w.LimitingUnit) : t["Pos_WhShort"])));
        NoWarehouseEnough = !list.Any(w => w.Sufficient);
        var best = WarehouseChoices.FirstOrDefault(w => w.Availability.Sufficient)
            ?? WarehouseChoices.FirstOrDefault(w => w.Availability.WarehouseId == (_orderWarehouse ?? _till?.WarehouseId)) ?? WarehouseChoices[0];
        best.IsSelected = true;
        WarehousePickTitle = product.Name;
        UseForOrder = false;
        _warehousePick = new TaskCompletionSource<WarehouseAvailability?>();
        IsPickingWarehouse = true;
        return _warehousePick.Task;
    }

    [RelayCommand]
    private void ConfirmWarehouse()
    {
        var chosen = WarehouseChoices.FirstOrDefault(w => w.IsSelected)?.Availability;
        if (chosen is null)
        {
            return;
        }

        if (UseForOrder)
        {
            _orderWarehouse = chosen.WarehouseId == _till?.WarehouseId ? null : chosen.WarehouseId;
        }

        IsPickingWarehouse = false;
        _warehousePick?.TrySetResult(chosen);
    }

    [RelayCommand]
    private void CancelWarehouse()
    {
        IsPickingWarehouse = false;
        _warehousePick?.TrySetResult(null);
    }

    // ---- variants and options picker ----------------------------------------------------------

    /// <summary>True when no panel (payment, options, sales...) is open: the screen behind takes input.</summary>
    public bool NoPanel => !(NeedsShift || IsShowingShift || IsCashMove || IsClosingShift || IsShowingDay || IsPickingWarehouse || IsPicking || IsRecalling || IsPaying || IsShowingSales || IsReturning || IsAddingCustomer);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoPanel))]
    public partial bool IsPicking { get; set; }

    [ObservableProperty]
    public partial string? PickTitle { get; set; }

    public ObservableCollection<PickVariant> PickVariants { get; } = [];

    public ObservableCollection<PickGroup> PickGroups { get; } = [];

    private PosProductDto? _picking;

    private async Task OpenPickerAsync(PosProductDto product)
    {
        _picking = product;
        PickTitle = product.Name;
        PickVariants.ReplaceAll(product.Variants.Select(v => new PickVariant(v, Money(v.Price))));
        if (PickVariants.Count > 0)
        {
            PickVariants[0].IsSelected = true;
        }

        PickGroups.Clear();
        if (product.HasOptions)
        {
            try
            {
                var c = await api.GetAsync<CompositionDto>(CompositionApi.Composition(product.Id)).ConfigureAwait(true);
                foreach (var g in c?.OptionGroups ?? [])
                {
                    PickGroups.Add(new PickGroup(g, g.Choices.Select(ch => new PickChoice(ch, ch.Price is > 0 ? "+" + Money(ch.Price.Value) : string.Empty)).ToList()));
                }
            }
            catch (HttpRequestException)
            {
                Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
                return;
            }
        }

        IsPicking = true;
    }

    [RelayCommand]
    private async Task ConfirmPickAsync()
    {
        if (_picking is null)
        {
            return;
        }

        foreach (var g in PickGroups)
        {
            var chosen = g.Choices.Count(c => c.IsSelected);
            if ((g.Group.Required && chosen < Math.Max(1, g.Group.MinChoices)) || chosen < g.Group.MinChoices || (g.Group.MaxChoices > 0 && chosen > g.Group.MaxChoices))
            {
                Show(string.Format(LocalizationManager.Instance.Culture, LocalizationManager.Instance["Pos_ChooseOptions"], g.Group.Name), error: true);
                return;
            }
        }

        var variant = PickVariants.FirstOrDefault(v => v.IsSelected)?.Variant;
        if (_picking.Variants.Count > 0 && variant is null)
        {
            Show(LocalizationManager.Instance["Pos_ChooseVariant"], error: true);
            return;
        }

        var choices = PickGroups.SelectMany(g => g.Choices.Where(c => c.IsSelected)).ToList();
        var options = choices.Count > 0 ? choices.Select(c => new ChosenOption(c.Choice.Id!.Value)).ToList() : null;
        var text = choices.Count > 0 ? string.Join(", ", choices.Select(c => c.Choice.Product)) : null;
        IsPicking = false;
        await AddAsync(_picking, variant, 1, options, text).ConfigureAwait(true);
    }

    [RelayCommand]
    private void CancelPick() => IsPicking = false;

    // ---- park / recall ------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoPanel))]
    public partial bool IsRecalling { get; set; }

    [RelayCommand]
    private void Park()
    {
        if (Cart.Count == 0)
        {
            return;
        }

        Parked.Add(new ParkedCart(DateTime.Now, Customer, Cart.ToList(), CartDiscount, Total));
        Cart.Clear();
        CartDiscount = 0;
        Customer = Customers.FirstOrDefault(c => c.IsWalkIn);
        TotalsChanged();
        Show(LocalizationManager.Instance["Pos_Parked"], error: false);
    }

    [RelayCommand]
    private void Recall(ParkedCart? parked)
    {
        if (parked is null)
        {
            IsRecalling = Parked.Count > 0;
            return;
        }

        if (Cart.Count > 0)
        {
            Park();
        }

        Parked.Remove(parked);
        Customer = Customers.FirstOrDefault(c => c.Id == parked.Customer?.Id) ?? Customer;
        foreach (var l in parked.Lines)
        {
            Cart.Add(l);
        }

        CartDiscount = parked.CartDiscount;
        IsRecalling = false;
        TotalsChanged();
    }

    [RelayCommand]
    private void CloseRecall() => IsRecalling = false;

    // ---- payment ------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoPanel))]
    public partial bool IsPaying { get; set; }

    [ObservableProperty]
    public partial PaymentMethodDto? PayMethod { get; set; }

    [ObservableProperty]
    public partial double PayAmount { get; set; }

    [ObservableProperty]
    public partial string? PayReference { get; set; }

    [ObservableProperty]
    public partial double Tip { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    public decimal Due => Total + (decimal)Tip;

    public decimal PaidSoFar => Payments.Sum(p => p.Amount);

    public string PaidText => Money(PaidSoFar);

    /// <summary>"Remaining 40.00" while short, "Change 10.00" once covered.</summary>
    public string RemainingText
    {
        get
        {
            var t = LocalizationManager.Instance;
            var rest = Due - PaidSoFar;
            return rest > 0 ? $"{t["Pos_Remaining"]} {Money(rest)}" : $"{t["Pos_Change"]} {Money(-rest)}";
        }
    }

    partial void OnTipChanged(double value) => TotalsChanged();

    public IReadOnlyList<decimal> QuickAmounts
    {
        get
        {
            var due = Math.Max(0, Due - PaidSoFar);
            var list = new List<decimal> { due };
            foreach (var note in new[] { 50m, 100m, 200m, 500m, 1000m })
            {
                var up = Math.Ceiling(due / note) * note;
                if (up > due && !list.Contains(up))
                {
                    list.Add(up);
                }
            }

            return list.Take(5).ToList();
        }
    }

    [RelayCommand]
    private async Task PayAsync()
    {
        if (Cart.Count == 0)
        {
            Show(LocalizationManager.Instance["Pos_EmptyCart"], error: true);
            return;
        }

        if (!IsCashSale)
        {
            await SubmitAsync().ConfigureAwait(true); // credit and internal: nothing to pay now
            return;
        }

        Payments.Clear();
        Tip = 0;
        PayMethod = Methods.FirstOrDefault(m => m.Kind == 0) ?? Methods.FirstOrDefault();
        PayAmount = (double)Due;
        PayReference = null;
        IsPaying = true;
        TotalsChanged();
        OnPropertyChanged(nameof(QuickAmounts));
    }

    [RelayCommand]
    private void SetAmount(decimal amount) => PayAmount = (double)amount;

    [RelayCommand]
    private void ChooseMethod(PaymentMethodDto? method)
    {
        if (method is not null)
        {
            PayMethod = method;
            PayAmount = (double)Math.Max(0, Due - PaidSoFar);
        }
    }

    [RelayCommand]
    private void AddPayment()
    {
        if (PayMethod is null || PayAmount <= 0)
        {
            return;
        }

        if (PayMethod.NeedsReference && string.IsNullOrWhiteSpace(PayReference))
        {
            Show(LocalizationManager.Instance["Pos_NeedReference"], error: true);
            return;
        }

        Payments.Add(new PaymentRow(PayMethod, (decimal)PayAmount, PayReference));
        PayReference = null;
        PayAmount = (double)Math.Max(0, Due - PaidSoFar);
        TotalsChanged();
        OnPropertyChanged(nameof(QuickAmounts));
    }

    [RelayCommand]
    private void RemovePayment(PaymentRow? row)
    {
        if (row is not null)
        {
            Payments.Remove(row);
            TotalsChanged();
            OnPropertyChanged(nameof(QuickAmounts));
        }
    }

    [RelayCommand]
    private void ClosePayment() => IsPaying = false;

    /// <summary>Confirm: the amount typed counts as the last payment when nothing was added yet.</summary>
    [RelayCommand]
    private async Task ConfirmPaymentAsync()
    {
        if (PayAmount > 0 && PaidSoFar < Due)
        {
            AddPayment();
        }

        if (PaidSoFar < Due)
        {
            Show(RemainingText, error: true);
            return;
        }

        await SubmitAsync().ConfigureAwait(true);
    }

    /// <summary>Sends the sale; when the server asks for a manager (discount, price, credit, stock), asks and sends again.</summary>
    private async Task SubmitAsync()
    {
        var t = LocalizationManager.Instance;
        var approvalsGiven = new List<ApprovalRef>(_stockApprovals);
        var clientId = Guid.NewGuid();
        IsBusy = true;
        try
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var request = new CreatePosSaleRequest(clientId, DocumentType?.Value ?? 0, Customer?.Id, null,
                    Cart.Select(l => new PosLineRequest(l.ProductId, l.VariantId, l.Qty, l.Options, null, null, 0, l.WarehouseId)).ToList(),
                    (decimal)CartDiscount, IsCashSale ? (decimal)Tip : 0,
                    IsCashSale ? Payments.Select(p => new PosPaymentRequest(p.Method.Id, p.Amount, p.Reference)).ToList() : [], null, approvalsGiven);
                var result = await api.SendJsonAsync<PosSaleResult>(HttpMethod.Post, SalesApi.Sales, request).ConfigureAwait(true);
                if (result is { ErrorCode: "approval.required", ApprovalAction: { } action })
                {
                    var approval = await approvals.RequestAsync(action, result.ErrorMessage ?? t["Pos_NeedsManager"], requireReason: false).ConfigureAwait(true);
                    if (approval is null)
                    {
                        return;
                    }

                    approvalsGiven.Add(new ApprovalRef(action, approval.Value == Guid.Empty ? Guid.NewGuid() : approval.Value));
                    continue;
                }

                if (result is not { Success: true, Id: { } id })
                {
                    if (result?.ErrorCode is "pos.no_shift" or "pos.day_closed")
                    {
                        IsPaying = false;
                        await LoadShiftAsync().ConfigureAwait(true);
                    }

                    var key = t["PosErr_" + (result?.ErrorCode ?? "failed").Replace('.', '_')];
                    Show(key.StartsWith('[') ? result?.ErrorMessage ?? t["Common_Error"] : key, error: true);
                    return;
                }

                LastSale = result.Change > 0
                    ? string.Format(t.Culture, t["Pos_DoneChange"], result.Number, Money(result.Total), Money(result.Change))
                    : string.Format(t.Culture, t["Pos_Done"], result.Number, Money(result.Total));
                IsPaying = false;
                ClearCart();
                await PrintReceiptAsync(id, copy: false).ConfigureAwait(true);
                await RefreshCardsAsync().ConfigureAwait(true); // stock on the cards after this sale
                return;
            }
        }
        catch (HttpRequestException)
        {
            Show(t["Server_Unreachable"], error: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Receipt: printed straight away when this PC's receipt printer is set to print without preview, else previewed.</summary>
    private async Task PrintReceiptAsync(Guid saleId, bool copy)
    {
        try
        {
            var doc = await api.GetAsync<RenderedDocumentDto>(SalesApi.Receipt(saleId, copy)).ConfigureAwait(true);
            if (doc is null)
            {
                return;
            }

            if (!copy && await printer.AutoPrintAsync(doc, PrintSlots.PosReceipt, LocalizationManager.Instance["Pos_Receipt"]).ConfigureAwait(true))
            {
                return;
            }

            await printer.PrintAsync(doc, PrintSlots.PosReceipt, LocalizationManager.Instance["Pos_Receipt"]).ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    // ---- today's sales: re-print, cancel, return ----------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoPanel))]
    public partial bool IsShowingSales { get; set; }

    [RelayCommand]
    private async Task ShowSalesAsync()
    {
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            RecentSales.ReplaceAll(await api.GetAsync<List<PosSaleSummary>>($"{SalesApi.Sales}?from={today}&to={today}").ConfigureAwait(true));
            IsShowingSales = true;
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void CloseSales() => IsShowingSales = false;

    [RelayCommand]
    private Task ReprintAsync(PosSaleSummary? sale) => sale is null ? Task.CompletedTask : PrintReceiptAsync(sale.Id, copy: true);

    /// <summary>
    /// Invoice for a sale: a credit sale already has its FT (re-printed); a cash sale gets an FR for
    /// the customer chosen on the cart (the walk-in customer can't get one).
    /// </summary>
    [RelayCommand]
    private async Task InvoiceSaleAsync(PosSaleSummary? sale)
    {
        if (sale is null)
        {
            return;
        }

        var t = LocalizationManager.Instance;
        try
        {
            var r = await api.SendJsonAsync<InvoiceResult>(HttpMethod.Post, InvoiceApi.FromSale(sale.Id), new IssueInvoiceRequest(Customer?.Id)).ConfigureAwait(true);
            if (r is not { Success: true, Id: { } id })
            {
                var key = t["InvErr_" + (r?.ErrorCode ?? "failed").Replace('.', '_')];
                Show(key.StartsWith('[') ? r?.ErrorMessage ?? t["Common_Error"] : key, error: true);
                return;
            }

            Show(string.Format(t.Culture, t["Inv_Issued"], r.Number), error: false);
            if (await Printing.DocumentPreview.ShowAsync(api, InvoiceApi.Print(id), "Inv_Title", ErpPos.Settings.Contracts.PrintSlots.Sales).ConfigureAwait(true) is { } error)
            {
                Show(error, error: true);
            }
        }
        catch (HttpRequestException)
        {
            Show(t["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task VoidSaleAsync(PosSaleSummary? sale)
    {
        if (sale is null)
        {
            return;
        }

        var t = LocalizationManager.Instance;
        var route = SalesApi.Void(sale.Id);
        var body = new VoidSaleRequest(t["Pos_VoidReason"]);
        try
        {
            var (result, needsApproval) = await api.SendActionAsync<PosSaleResult>(HttpMethod.Post, route, body, null).ConfigureAwait(true);
            if (needsApproval)
            {
                var approval = await approvals.RequestAsync(SalesPermissions.Void, string.Format(t.Culture, t["Pos_ApproveVoid"], sale.Number), requireReason: true, sale.Id, "pos_sale").ConfigureAwait(true);
                if (approval is null)
                {
                    return;
                }

                (result, _) = await api.SendActionAsync<PosSaleResult>(HttpMethod.Post, route, body, approval).ConfigureAwait(true);
            }

            Show(result is { Success: true } ? string.Format(t.Culture, t["Pos_Voided"], sale.Number) : result?.ErrorMessage ?? t["Common_Error"], result is not { Success: true });
            await ShowSalesAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(t["Server_Unreachable"], error: true);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoPanel))]
    public partial bool IsReturning { get; set; }

    [ObservableProperty]
    public partial PosSaleSummary? ReturningSale { get; set; }

    [ObservableProperty]
    public partial string? ReturnReason { get; set; }

    [RelayCommand]
    private async Task StartReturnAsync(PosSaleSummary? sale)
    {
        if (sale is null)
        {
            return;
        }

        try
        {
            var detail = await api.GetAsync<PosSaleDto>(SalesApi.Sale(sale.Id)).ConfigureAwait(true);
            ReturnLines.ReplaceAll(detail?.Lines.Where(l => l.Qty > l.ReturnedQty).Select(l => new ReturnRow(l)) ?? []);
            (ReturningSale, ReturnReason, IsReturning) = (sale, null, true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task ConfirmReturnAsync()
    {
        var t = LocalizationManager.Instance;
        var lines = ReturnLines.Where(l => l.ReturnQty > 0).Select(l => new ReturnLineRequest(l.Line.Id, (decimal)l.ReturnQty)).ToList();
        if (ReturningSale is null || lines.Count == 0 || string.IsNullOrWhiteSpace(ReturnReason))
        {
            Show(t["Pos_ReturnHint"], error: true);
            return;
        }

        var request = new CreateReturnRequest(Guid.NewGuid(), ReturningSale.Id, lines, [], ReturnReason.Trim());
        try
        {
            var (result, needsApproval) = await api.SendActionAsync<PosSaleResult>(HttpMethod.Post, SalesApi.Returns, request, null).ConfigureAwait(true);
            if (needsApproval)
            {
                var approval = await approvals.RequestAsync(SalesPermissions.Refund, string.Format(t.Culture, t["Pos_ApproveReturn"], ReturningSale.Number), requireReason: false, ReturningSale.Id, "pos_sale").ConfigureAwait(true);
                if (approval is null)
                {
                    return;
                }

                (result, _) = await api.SendActionAsync<PosSaleResult>(HttpMethod.Post, SalesApi.Returns, request, approval).ConfigureAwait(true);
            }

            if (result is { Success: true, Id: { } id })
            {
                IsReturning = false;
                LastSale = string.Format(t.Culture, t["Pos_Returned"], result.Number, Money(result.Total));
                await PrintReceiptAsync(id, copy: false).ConfigureAwait(true);
                await ShowSalesAsync().ConfigureAwait(true);
                return;
            }

            Show(result?.ErrorMessage ?? t["Common_Error"], error: true);
        }
        catch (HttpRequestException)
        {
            Show(t["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void CancelReturn() => IsReturning = false;

    // ---- new customer -------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoPanel))]
    public partial bool IsAddingCustomer { get; set; }

    [ObservableProperty]
    public partial string? NewCustomerName { get; set; }

    [ObservableProperty]
    public partial string? NewCustomerNuit { get; set; }

    [ObservableProperty]
    public partial string? NewCustomerPhone { get; set; }

    [RelayCommand]
    private void AddCustomer() => (NewCustomerName, NewCustomerNuit, NewCustomerPhone, IsAddingCustomer) = (null, null, null, true);

    [RelayCommand]
    private void CancelCustomer() => IsAddingCustomer = false;

    [RelayCommand]
    private async Task SaveCustomerAsync()
    {
        if (string.IsNullOrWhiteSpace(NewCustomerName))
        {
            return;
        }

        try
        {
            var result = await api.SendJsonAsync<SalesResultDto>(HttpMethod.Post, SalesApi.Customers,
                new SaveCustomerRequest(null, NewCustomerName, NewCustomerNuit, NewCustomerPhone, null, null, 0, 30, null, true, null)).ConfigureAwait(true);
            if (result is { Success: true, Id: { } id })
            {
                IsAddingCustomer = false;
                await LoadCustomersAsync().ConfigureAwait(true);
                Customer = Customers.FirstOrDefault(c => c.Id == id) ?? Customer;
                return;
            }

            Show(result?.ErrorMessage ?? LocalizationManager.Instance["Common_Error"], error: true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    /// <summary>ERP SaaS sent something new (a price, a product, a table…): reload what this screen shows.</summary>
    private async void OnLiveChanged(object? sender, string topic)
    {
        if (topic != ErpPos.Platform.Contracts.CloudRoutes.CatalogTopic || IsCloudRefreshing)
        {
            return;
        }

        if (Mode?.Value == 1)
        {
            await Restaurant.ReloadAsync().ConfigureAwait(true);
        }
        else if (!IsPaying && Cart.Count == 0)
        {
            await LoadAsync().ConfigureAwait(true); // not in the middle of a sale
        }
    }

    [ObservableProperty]
    public partial bool IsCloudRefreshing { get; set; }

    /// <summary>
    /// Refresh button: the server downloads everything from ERP SaaS again (users, products, prices, stock…) and
    /// updates it in place — sales and other local records are never deleted — then the products reload.
    /// </summary>
    [RelayCommand]
    private async Task RefreshCloudAsync()
    {
        if (IsCloudRefreshing)
        {
            return;
        }

        IsCloudRefreshing = true;
        var t = LocalizationManager.Instance;
        try
        {
            Show(t["Cloud_Refreshing"], error: false);
            var result = await api.SendJsonLongAsync<ErpPos.Platform.Contracts.CloudResult>(HttpMethod.Post, ErpPos.Platform.Contracts.CloudRoutes.Refresh, new { })
                .ConfigureAwait(true);
            Show(result is { Success: true } ? t["Cloud_Refreshed"] : result?.ErrorMessage ?? t["Cloud_RefreshFailed"], error: result is not { Success: true });
        }
        catch (HttpRequestException)
        {
            Show(t["Server_Unreachable"], error: true);
        }
        finally
        {
            IsCloudRefreshing = false;
        }

        await LoadAsync().ConfigureAwait(true);
    }

    private void Show(string text, bool error)
    {
        Message = text;
        MessageIsError = error;
    }
}

/// <summary>Result of a save in the Sales module (same shape as the server's).</summary>
public sealed record SalesResultDto(bool Success, string? ErrorCode, string? ErrorMessage, Guid? Id);

/// <summary>A product button on the POS grid.</summary>
/// <summary>
/// A product card, as the ERP SaaS POS card: type tag, "does not affect stock" tag, name, code, options / ingredients /
/// variants counts, price and what the active warehouse can sell.
/// </summary>
public sealed record PosTile(PosProductDto Product, string PriceText)
{
    public string Name => Product.Name;

    public string Code => Product.Code;

    /// <summary>ERP SaaS type tag: Product (blue), Service (cyan), Kit (amber). A dish is a product with a recipe.</summary>
    public string TypeKey => Product.Kind switch { 1 => "PosType_Service", 3 => "PosType_Kit", _ => "PosType_Product" };

    public string TypeBackground => Product.Kind switch { 1 => "#0DCAF0", 3 => "#FFC107", _ => "#0D6EFD" };

    public string TypeForeground => Product.Kind is 1 or 3 ? "#212529" : "#FFFFFF";

    /// <summary>"Does not affect stock" tag (kits, and products marked so).</summary>
    public bool ShowNoStockTag => !Product.AffectsStock;

    public string CountsText => string.Format(Localization.LocalizationManager.Instance.Culture, Localization.LocalizationManager.Instance["Pos_CardCounts"],
        Product.OptionsCount, Product.IngredientsCount, Product.VariantsCount);

    /// <summary>What the active warehouse can sell ("12 un"); "—" when not known; hidden for services.</summary>
    public string? StockText => Product.Kind == 1 && Product.Stock is null ? null
        : Product.Stock is { } q ? $"{q.ToString("0.##", Localization.LocalizationManager.Instance.Culture)} {Product.Unit}".TrimEnd() : "—";

    public bool HasStockText => StockText is not null;

    /// <summary>Button colour from the product (e.g. "#C62828"), else the theme.</summary>
    public string? Color => string.IsNullOrWhiteSpace(Product.PosColor) ? null : Product.PosColor;
}

/// <summary>A line in the cart.</summary>
public sealed partial class CartLine(Guid productId, Guid? variantId, string name, IReadOnlyList<ChosenOption>? options, string? optionsText, Action changed) : ObservableObject
{
    public Guid ProductId { get; } = productId;

    public Guid? VariantId { get; } = variantId;

    public string Name { get; } = name;

    public IReadOnlyList<ChosenOption>? Options { get; } = options;

    public string? OptionsText { get; } = optionsText;

    /// <summary>Sold from this warehouse instead of the till's (null = the till's).</summary>
    public Guid? WarehouseId { get; init; }

    /// <summary>Small tag on the line when it isn't the till's warehouse.</summary>
    public string? WarehouseName { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Amount), nameof(AmountText), nameof(QtyText))]
    public partial decimal Qty { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Amount), nameof(AmountText), nameof(PriceText))]
    public partial decimal UnitPrice { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Amount), nameof(AmountText))]
    public partial bool PriceIncludesTax { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Amount), nameof(AmountText))]
    public partial decimal TaxRate { get; set; }

    /// <summary>What the customer pays for the line (tax added when prices exclude it).</summary>
    public decimal Amount => Math.Round(Qty * UnitPrice * (PriceIncludesTax ? 1 : 1 + (TaxRate / 100m)), 2, MidpointRounding.AwayFromZero);

    public string AmountText => PosViewModel.Money(Amount);

    public string PriceText => PosViewModel.Money(UnitPrice);

    public string QtyText => Qty.ToString("0.###", LocalizationManager.Instance.Culture);

    partial void OnQtyChanged(decimal value) => changed();

    partial void OnUnitPriceChanged(decimal value) => changed();
}

public sealed record PaymentRow(PaymentMethodDto Method, decimal Amount, string? Reference)
{
    public string AmountText => PosViewModel.Money(Amount);
}

public sealed record ParkedCart(DateTime At, CustomerDto? Customer, IReadOnlyList<CartLine> Lines, double CartDiscount, decimal Total)
{
    public string Label => $"{At:HH:mm}  ·  {Customer?.Name}  ·  {Lines.Count}  ·  {PosViewModel.Money(Total)}";
}

public sealed partial class PickWarehouse(WarehouseAvailability availability, string availableText, string statusText) : ObservableObject
{
    public WarehouseAvailability Availability { get; } = availability;

    public string AvailableText { get; } = availableText;

    public string StatusText { get; } = statusText;

    public bool Sufficient => Availability.Sufficient;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public sealed partial class PickVariant(PosVariantDto variant, string priceText) : ObservableObject
{
    public PosVariantDto Variant { get; } = variant;

    public string PriceText { get; } = priceText;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public sealed record PickGroup(OptionGroupDto Group, IReadOnlyList<PickChoice> Choices)
{
    public string Rule => Group.MaxChoices > 0 ? $"{Group.MinChoices}–{Group.MaxChoices}" : $"{Group.MinChoices}+";
}

public sealed partial class PickChoice(OptionChoiceDto choice, string priceText) : ObservableObject
{
    public OptionChoiceDto Choice { get; } = choice;

    public string PriceText { get; } = priceText;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>A sale line that can come back, with the quantity to return.</summary>
public sealed partial class ReturnRow(PosSaleLineDto line) : ObservableObject
{
    public PosSaleLineDto Line { get; } = line;

    public decimal Left => Line.Qty - Line.ReturnedQty;

    [ObservableProperty]
    public partial double ReturnQty { get; set; }
}

/// <summary>Shows a UTC time in the PC's local time.</summary>
public sealed class LocalTimeConverter : System.Windows.Data.IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is DateTime utc ? DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime() : value;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public partial class PosView
{
    public PosView() => InitializeComponent();
}
