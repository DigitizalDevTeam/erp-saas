using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Approvals;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Printing;
using ErpPos.Desktop.Services;
using ErpPos.Identity.Contracts;
using ErpPos.Inventory.Contracts;
using ErpPos.Sales.Contracts;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Restaurant POS (erp-saas <c>pos/index-restaurant</c>): the table map with live status, the order of a
/// table (sent lines with their kitchen status + new lines), send to production with kitchen / bar
/// tickets, table actions (move, join, split, guests, waiter), voids with approval, bill and payment.
/// </summary>
public sealed partial class RestaurantViewModel(IdentityApi api, ApprovalPrompt approvals, DocumentPrinter printer) : ObservableObject
{
    private PosCatalogDto _catalog = new([], []);
    private FloorDto? _floor;
    private TableOrderDto? _order;
    private Guid? _tableId;
    private int _orderType;
    private System.Windows.Threading.DispatcherTimer? _timer;

    public ObservableCollection<OptionItem> Areas { get; } = [];

    public ObservableCollection<TableTile> Tables { get; } = [];

    public ObservableCollection<OrderSummaryDto> Others { get; } = [];

    public ObservableCollection<OptionItem> Categories { get; } = [];

    public ObservableCollection<PosTile> Tiles { get; } = [];

    public ObservableCollection<SentLineRow> Sent { get; } = [];

    public ObservableCollection<NewLine> New { get; } = [];

    /// <summary>Other open checks of the same table (after a split).</summary>
    public ObservableCollection<OrderSummaryDto> Checks { get; } = [];

    [ObservableProperty]
    public partial OptionItem? Area { get; set; }

    [ObservableProperty]
    public partial OptionItem? Category { get; set; }

    /// <summary>Second bar (ERP SaaS): subcategories of the chosen category, shown only when it has some.</summary>
    public ObservableCollection<OptionItem> Subcategories { get; } = [];

    [ObservableProperty]
    public partial OptionItem? Subcategory { get; set; }

    public bool HasSubcategories => Subcategories.Count > 0;

    [ObservableProperty]
    public partial string? Search { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFloor))]
    public partial bool IsOrder { get; set; }

    public bool IsFloor => !IsOrder;

    [ObservableProperty]
    public partial string? OrderTitle { get; set; }

    [ObservableProperty]
    public partial string? OrderInfo { get; set; }

    [ObservableProperty]
    public partial string TotalText { get; set; } = "0.00";

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    public bool HasOrder => _order is not null;

    // ---- permissions (erp-saas roles; the Hub checks again) -------------------------------------

    /// <summary>Pay / issue invoice: cashier and manager; the waiter has no Pay button (erp-saas).</summary>
    public bool CanPayOrder => HasOrder && api.Can(RestaurantPermissions.Pay);

    /// <summary>Join, move, transfer items, split.</summary>
    public bool CanTableTools => HasOrder && api.Can(RestaurantPermissions.TableTransfer);

    /// <summary>Cancel the whole order: directly or with a manager approval.</summary>
    public bool CanCancelOrder => HasOrder && api.PermissionLevel(SalesPermissions.Void) != PermissionMode.None;

    /// <summary>Void a sent line: directly or with a manager approval (erp-saas: manager password).</summary>
    public bool CanVoidLines => api.PermissionLevel(RestaurantPermissions.LineVoid) != PermissionMode.None;

    private void NotifyPermissions()
    {
        OnPropertyChanged(nameof(CanPayOrder));
        OnPropertyChanged(nameof(CanTableTools));
        OnPropertyChanged(nameof(CanCancelOrder));
        OnPropertyChanged(nameof(CanVoidLines));
        OnPropertyChanged(nameof(CanCloseTable));
    }

    public bool HasNew => New.Count > 0;

    public bool HasChecks => Checks.Count > 1;

    // ---- loading --------------------------------------------------------------------------------

    /// <summary>Called when the POS switches to restaurant mode.</summary>
    public async Task ActivateAsync()
    {
        NotifyPermissions(); // another user may have signed in (Switch user)
        await StartAsync().ConfigureAwait(true);
    }

    private async Task StartAsync()
    {
        if (_timer is null)
        {
            // Table status and "ready" lines refresh on their own (erp-saas reloaded every 60 s).
            _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _timer.Tick += async (_, _) => await RefreshAsync().ConfigureAwait(true);
        }

        _timer.Start();
        try
        {
            _till ??= await api.GetAsync<TillDto>(SalesApi.MyTill).ConfigureAwait(true);
            _catalog = await api.GetAsync<PosCatalogDto>(SalesApi.Catalog).ConfigureAwait(true) ?? new([], []);
            var keep = Category?.Id;
            Categories.ReplaceAll(PosCategories.TopLevel(_catalog));
            Category = Categories.FirstOrDefault(c => c.Id == keep) ?? Categories[0];
            OnCategoryChanged(Category); // same value after a reload: refresh its subcategories anyway
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }

        await LoadFloorAsync().ConfigureAwait(true);
    }

    public void Deactivate() => _timer?.Stop();

    /// <summary>Menu, prices and floor again from the server (after ERP SaaS changes arrive).</summary>
    public Task ReloadAsync() => StartAsync();

    [ObservableProperty]
    public partial bool IsCloudRefreshing { get; set; }

    /// <summary>
    /// Refresh button: the server downloads everything from ERP SaaS again (users, products, prices, tables, stock…)
    /// and updates it in place — sales and other local records are never deleted — then this screen reloads.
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

        await StartAsync().ConfigureAwait(true);
    }

    private async Task RefreshAsync()
    {
        if (IsBusy || IsPicking || IsPaying || IsChoosingTable || IsSplitting || IsEditing || IsVoiding)
        {
            return;
        }

        await LoadFloorAsync().ConfigureAwait(true);
        if (IsOrder && _order is not null)
        {
            await LoadOrderAsync(_order.Summary.Id).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task LoadFloorAsync()
    {
        try
        {
            _floor = await api.GetAsync<FloorDto>(RestaurantApi.Floor).ConfigureAwait(true);
            if (_floor is null)
            {
                return;
            }

            var keep = Area?.Id;
            Areas.ReplaceAll([new OptionItem(null, "Rest_AllAreas"), .. _floor.Areas.Select(a => new OptionItem(a.Id, a.Name))]);
            Area = Areas.FirstOrDefault(a => a.Id == keep) ?? Areas[0];
            FilterTables();
            Others.ReplaceAll(_floor.Others);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    partial void OnAreaChanged(OptionItem? value) => FilterTables();

    private void FilterTables()
    {
        Tables.ReplaceAll((_floor?.Tables ?? []).Where(t => Area?.Id is not { } a || t.AreaId == a).Select(t => new TableTile(t)));
        OnPropertyChanged(nameof(UseLayout));
        OnPropertyChanged(nameof(LayoutWidth));
        OnPropertyChanged(nameof(LayoutHeight));
    }

    /// <summary>Every table of the area was placed in the floor designer: draw the plan instead of a list of tiles.</summary>
    public bool UseLayout => Tables.Count > 0 && Tables.All(t => t.IsPlaced);

    public double LayoutWidth => Tables.Count == 0 ? 0 : Tables.Max(t => t.Left + t.PxWidth) + 20;

    public double LayoutHeight => Tables.Count == 0 ? 0 : Tables.Max(t => t.Top + t.PxHeight) + 20;

    partial void OnCategoryChanged(OptionItem? value)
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
        if (PosCategories.WithDescendants(_catalog, Subcategory?.Id ?? Category?.Id) is { } ids && string.IsNullOrEmpty(s))
        {
            list = list.Where(p => p.CategoryId is { } pc && ids.Contains(pc));
        }

        if (!string.IsNullOrEmpty(s))
        {
            list = list.Where(p => p.Name.Contains(s, StringComparison.CurrentCultureIgnoreCase) || p.Code.Contains(s, StringComparison.OrdinalIgnoreCase));
        }

        Tiles.ReplaceAll(list.Take(200).Select(p => new PosTile(p, PosViewModel.Money(p.Variants.Count > 0 ? p.Variants.Min(v => v.Price) : p.Price))));
    }

    // ---- opening a table / order ----------------------------------------------------------------

    [RelayCommand]
    private async Task OpenTableAsync(TableTile? tile)
    {
        if (tile is null)
        {
            return;
        }

        if (IsChoosingTable)
        {
            await ChooseTableAsync(tile).ConfigureAwait(true);
            return;
        }

        (_tableId, _orderType) = (tile.Id, 0);
        New.Clear();
        _stockApprovals.Clear();
        Checks.ReplaceAll(tile.Table.Orders);
        if (tile.Table.Orders.Count > 0)
        {
            await LoadOrderAsync(tile.Table.Orders[0].Id).ConfigureAwait(true);
        }
        else
        {
            _order = null;
            Sent.Clear();
            (OrderTitle, OrderInfo) = (tile.Name, LocalizationManager.Instance["Rest_NewOrder"]);
            Recalc();
        }

        IsOrder = true;
    }

    [RelayCommand]
    private async Task OpenOrderAsync(OrderSummaryDto? order)
    {
        if (order is null)
        {
            return;
        }

        (_tableId, _orderType) = (order.TableId, order.Type);
        New.Clear();
        _stockApprovals.Clear();
        await LoadOrderAsync(order.Id).ConfigureAwait(true);
        IsOrder = true;
    }

    [RelayCommand]
    private void NewTakeaway(string? type)
    {
        (_tableId, _orderType, _order) = (null, int.TryParse(type, out var t) ? t : 1, null);
        New.Clear();
        _stockApprovals.Clear();
        Sent.Clear();
        Checks.Clear();
        (OrderTitle, OrderInfo) = (LocalizationManager.Instance["Rest_Type_" + _orderType], LocalizationManager.Instance["Rest_NewOrder"]);
        (EditGuests, EditCustomer, EditPhone, EditNote) = (0, null, null, null);
        Recalc();
        IsOrder = true;
        IsEditing = true; // name and phone first (erp-saas asks them for takeaway / delivery)
    }

    private async Task LoadOrderAsync(Guid id)
    {
        try
        {
            _order = await api.GetAsync<TableOrderDto>(RestaurantApi.Order(id)).ConfigureAwait(true);
            if (_order is null)
            {
                return;
            }

            var t = LocalizationManager.Instance;
            var s = _order.Summary;
            OrderTitle = s.Table ?? s.CustomerName ?? t["Rest_Type_" + s.Type];
            OrderInfo = string.Join("  ·  ", new[]
            {
                $"{t["Rest_Order"]} {s.Number}",
                s.Guests > 0 ? string.Format(t.Culture, t["Rest_GuestsN"], s.Guests) : null,
                s.Waiter,
                s.OpenedAtUtc.ToLocalTime().ToString("HH:mm", t.Culture),
            }.Where(x => !string.IsNullOrEmpty(x)));
            Sent.ReplaceAll(_order.Lines.Select(l => new SentLineRow(l)));
            if (_tableId is { } table && _floor?.Tables.FirstOrDefault(x => x.Id == table) is { } ft)
            {
                Checks.ReplaceAll(ft.Orders);
            }

            Recalc();
        }
        catch (HttpRequestException)
        {
            Show(t: LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task BackToFloorAsync()
    {
        if (New.Count > 0)
        {
            Show(LocalizationManager.Instance["Rest_UnsentLeft"], error: true);
            New.Clear();
            _stockApprovals.Clear();
        }

        IsOrder = false;
        _order = null;
        await LoadFloorAsync().ConfigureAwait(true);
    }

    private void Recalc()
    {
        var subtotal = OrderSubtotal;
        var discount = DiscountAmount(subtotal);
        (SubtotalText, DiscountText, TotalText) = (PosViewModel.Money(subtotal), PosViewModel.Money(discount), PosViewModel.Money(subtotal - discount));
        OnPropertyChanged(nameof(HasOrder));
        OnPropertyChanged(nameof(HasNew));
        OnPropertyChanged(nameof(HasChecks));
        NotifyPermissions();
    }

    // ---- adding lines ---------------------------------------------------------------------------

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

        if (await StockGateAsync(tile.Product, null, null, 1).ConfigureAwait(true))
        {
            Add(tile.Product, null, null, null);
        }
    }

    private TillDto? _till;

    /// <summary>Manager approvals given while adding (selling below zero), sent with the kitchen order.</summary>
    private readonly List<ApprovalRef> _stockApprovals = [];

    /// <summary>
    /// As ERP SaaS when a product is added (PosWarehouseAvailabilityService + negativeStockGate): can the till's
    /// warehouse cover it (recipe, options, kit included)? If not: allowed negative / out of stock / manager now.
    /// </summary>
    private async Task<bool> StockGateAsync(PosProductDto product, PosVariantDto? variant, IReadOnlyList<ChosenOption>? options, decimal adding)
    {
        if (product.Kind == 1 || _till is not { WarehouseId: { } warehouse })
        {
            return true; // a service; or no till warehouse (the server checks again when sending)
        }

        var already = New.Where(n => n.Product.Id == product.Id && n.Variant?.Id == variant?.Id && n.Options is null && options is null).Sum(n => n.Qty);
        WarehouseAvailability? at = null;
        try
        {
            var list = await api.SendJsonAsync<List<WarehouseAvailability>>(HttpMethod.Post, CompositionApi.Availability,
                new AvailabilityRequest(new SaleLineRequest(product.Id, variant?.Id, already + adding, options), [warehouse], _till.BranchId, warehouse)).ConfigureAwait(true);
            at = list?.FirstOrDefault(w => w.WarehouseId == warehouse);
        }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException)
        {
            // No answer: add; the server checks again when the order is sent.
        }

        var (outcome, approval) = await PosStockGate.CheckAsync(approvals, product, at, already + adding).ConfigureAwait(true);
        if (outcome == PosStockGate.Outcome.OutOfStock)
        {
            Show(LocalizationManager.Instance["Pos_OutOfStock"], error: true);
        }

        if (approval is not null)
        {
            _stockApprovals.Add(approval);
        }

        return outcome == PosStockGate.Outcome.Proceed;
    }

    private void Add(PosProductDto product, PosVariantDto? variant, IReadOnlyList<ChosenOption>? options, string? optionsText)
    {
        var same = options is null ? New.FirstOrDefault(n => n.Product.Id == product.Id && n.Variant?.Id == variant?.Id && n.Options is null && n.Note is null) : null;
        if (same is not null)
        {
            same.Qty++;
        }
        else
        {
            New.Add(new NewLine(product, variant, options, optionsText, Recalc) { Qty = 1 });
        }

        Recalc();
    }

    [RelayCommand]
    private async Task MoreAsync(NewLine? line)
    {
        if (line is not null && await StockGateAsync(line.Product, line.Variant, line.Options, 1).ConfigureAwait(true))
        {
            line.Qty++;
            Recalc();
        }
    }

    [RelayCommand]
    private void Less(NewLine? line)
    {
        if (line is null)
        {
            return;
        }

        if (line.Qty <= 1)
        {
            New.Remove(line);
            Recalc();
        }
        else
        {
            line.Qty--;
        }
    }

    // ---- variants / options picker (same rules as the retail POS) -------------------------------

    private PosProductDto? _picking;

    [ObservableProperty]
    public partial bool IsPicking { get; set; }

    [ObservableProperty]
    public partial string? PickTitle { get; set; }

    public ObservableCollection<PickVariant> PickVariants { get; } = [];

    public ObservableCollection<PickGroup> PickGroups { get; } = [];

    private async Task OpenPickerAsync(PosProductDto product)
    {
        _picking = product;
        PickTitle = product.Name;
        PickVariants.ReplaceAll(product.Variants.Select(v => new PickVariant(v, PosViewModel.Money(v.Price))));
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
                    PickGroups.Add(new PickGroup(g, g.Choices.Select(ch => new PickChoice(ch, ch.Price is > 0 ? "+" + PosViewModel.Money(ch.Price.Value) : string.Empty)).ToList()));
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

        var t = LocalizationManager.Instance;
        foreach (var g in PickGroups)
        {
            var chosen = g.Choices.Count(c => c.IsSelected);
            if ((g.Group.Required && chosen < Math.Max(1, g.Group.MinChoices)) || chosen < g.Group.MinChoices || (g.Group.MaxChoices > 0 && chosen > g.Group.MaxChoices))
            {
                Show(string.Format(t.Culture, t["Pos_ChooseOptions"], g.Group.Name), error: true);
                return;
            }
        }

        var variant = PickVariants.FirstOrDefault(v => v.IsSelected)?.Variant;
        if (_picking.Variants.Count > 0 && variant is null)
        {
            Show(t["Pos_ChooseVariant"], error: true);
            return;
        }

        var choices = PickGroups.SelectMany(g => g.Choices.Where(c => c.IsSelected)).ToList();
        IsPicking = false;
        var product = _picking;
        var picked = choices.Count > 0 ? choices.Select(c => new ChosenOption(c.Choice.Id!.Value)).ToList() : null;
        if (!await StockGateAsync(product, variant, picked, 1).ConfigureAwait(true))
        {
            return;
        }

        Add(product, variant, choices.Count > 0 ? choices.Select(c => new ChosenOption(c.Choice.Id!.Value)).ToList() : null,
            choices.Count > 0 ? string.Join(", ", choices.Select(c => c.Choice.Product)) : null);
    }

    [RelayCommand]
    private void CancelPick() => IsPicking = false;

    // ---- send to production ---------------------------------------------------------------------

    [RelayCommand]
    private async Task SendAsync()
    {
        if (New.Count == 0)
        {
            return;
        }

        var t = LocalizationManager.Instance;
        var approvalsGiven = new List<ApprovalRef>(_stockApprovals);
        IsBusy = true;
        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var request = new SendOrderRequest(_order?.Summary.Id, _order is null ? _tableId : null, _orderType, _order?.Summary.Guests ?? (int)EditGuests,
                    _order is null ? EditCustomer : null, _order is null ? EditPhone : null,
                    New.Select(n => new SendLine(n.Product.Id, n.Variant?.Id, n.Qty, n.Options, n.OptionsText, n.Note)).ToList(), PrepMinutes is > 0 ? (int)PrepMinutes : null, approvalsGiven);
                var r = await api.SendJsonAsync<RestaurantResult>(HttpMethod.Post, RestaurantApi.Send, request).ConfigureAwait(true);
                if (r is { ErrorCode: "approval.required", ApprovalAction: { } action })
                {
                    var approval = await approvals.RequestAsync(action, r.ErrorMessage ?? t["Pos_NeedsManager"], requireReason: false).ConfigureAwait(true);
                    if (approval is null)
                    {
                        return;
                    }

                    approvalsGiven.Add(new ApprovalRef(action, approval.Value == Guid.Empty ? Guid.NewGuid() : approval.Value));
                    continue;
                }

                if (r is not { Success: true, OrderId: { } orderId })
                {
                    Show(ErrorText(r?.ErrorCode, r?.ErrorMessage), error: true);
                    return;
                }

                New.Clear();
                _stockApprovals.Clear();
                Show(t["Rest_Sent"], error: false);
                _catalog = await api.GetAsync<PosCatalogDto>(SalesApi.Catalog).ConfigureAwait(true) ?? _catalog; // stock on the cards
                FilterTiles();
                await LoadFloorAsync().ConfigureAwait(true);
                await LoadOrderAsync(orderId).ConfigureAwait(true);
                await PrintTicketsAsync(orderId, r.Round, r.Zones ?? []).ConfigureAwait(true);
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

    /// <summary>Kitchen / bar tickets go straight to this PC's kitchen-ticket printer (no preview: the kitchen screen shows them anyway).</summary>
    private async Task PrintTicketsAsync(Guid orderId, int round, IReadOnlyList<int> zones)
    {
        foreach (var zone in zones)
        {
            try
            {
                var doc = await api.GetAsync<RenderedDocumentDto>(RestaurantApi.Ticket(orderId, round, zone)).ConfigureAwait(true);
                if (doc is not null && !await printer.AutoPrintAsync(doc, PrintSlots.KitchenTicket, LocalizationManager.Instance["Rest_Ticket"]).ConfigureAwait(true))
                {
                    Show(LocalizationManager.Instance["Rest_NoTicketPrinter"], error: false);
                }
            }
#pragma warning disable CA1031 // a printer problem must never lose the order: it is already sent and on the kitchen screen
            catch (Exception e)
#pragma warning restore CA1031
            {
                Show($"{LocalizationManager.Instance["Rest_Ticket"]}: {e.Message}", error: true);
            }
        }
    }

    /// <summary>A voided line was already in the kitchen / bar: a void ticket tells them to stop it.</summary>
    private async Task PrintVoidTicketAsync(Guid lineId)
    {
        try
        {
            var doc = await api.GetAsync<RenderedDocumentDto>(RestaurantApi.VoidTicket(lineId)).ConfigureAwait(true);
            if (doc is not null)
            {
                await printer.AutoPrintAsync(doc, PrintSlots.KitchenTicket, LocalizationManager.Instance["Rest_VoidTicket"]).ConfigureAwait(true);
            }
        }
#pragma warning disable CA1031 // the void is done; a printer problem only costs the slip (the kitchen screen shows it anyway)
        catch (Exception e)
#pragma warning restore CA1031
        {
            Show($"{LocalizationManager.Instance["Rest_VoidTicket"]}: {e.Message}", error: true);
        }
    }

    // ---- line actions ---------------------------------------------------------------------------

    [RelayCommand]
    private async Task ServeAsync(SentLineRow? line)
    {
        if (line is null)
        {
            return;
        }

        await PostAsync(RestaurantApi.LineStatus(line.Id), new LineStatusRequest(3)).ConfigureAwait(true);
    }

    [ObservableProperty]
    public partial bool IsVoiding { get; set; }

    [ObservableProperty]
    public partial string? VoidTitle { get; set; }

    [ObservableProperty]
    public partial string? VoidReason { get; set; }

    private SentLineRow? _voiding;

    [RelayCommand]
    private void StartVoid(SentLineRow? line)
    {
        _voiding = line;
        VoidTitle = line is null ? LocalizationManager.Instance["Rest_CancelOrder"] : $"{LocalizationManager.Instance["Rest_VoidLine"]}: {line.Description}";
        VoidReason = null;
        IsVoiding = true;
    }

    [RelayCommand]
    private void CancelVoid() => IsVoiding = false;

    /// <summary>Void a sent line or cancel the whole order; "with approval" users get a manager's approval first.</summary>
    [RelayCommand]
    private async Task ConfirmVoidAsync()
    {
        var t = LocalizationManager.Instance;
        if (string.IsNullOrWhiteSpace(VoidReason) || _order is null)
        {
            Show(t["Rest_ReasonNeeded"], error: true);
            return;
        }

        var (route, body, action) = _voiding is { } l
            ? (RestaurantApi.VoidLine(l.Id), (object)new VoidLineRequest(VoidReason), RestaurantPermissions.LineVoid)
            : (RestaurantApi.Cancel(_order.Summary.Id), new CancelOrderRequest(VoidReason), SalesPermissions.Void);
        try
        {
            var (result, needsApproval) = await api.SendActionAsync<RestaurantResult>(HttpMethod.Post, route, body, null).ConfigureAwait(true);
            if (needsApproval)
            {
                var approval = await approvals.RequestAsync(action, VoidTitle ?? string.Empty, requireReason: false).ConfigureAwait(true);
                if (approval is null)
                {
                    return;
                }

                (result, _) = await api.SendActionAsync<RestaurantResult>(HttpMethod.Post, route, body, approval).ConfigureAwait(true);
            }

            if (result is not { Success: true })
            {
                Show(ErrorText(result?.ErrorCode, result?.ErrorMessage), error: true);
                return;
            }

            IsVoiding = false;
            if (_voiding is null)
            {
                await BackToFloorAsync().ConfigureAwait(true);
                return;
            }

            await PrintVoidTicketAsync(_voiding.Id).ConfigureAwait(true);
            await LoadOrderAsync(_order.Summary.Id).ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(t["Server_Unreachable"], error: true);
        }
    }

    // ---- table actions: move, join, split, guests / waiter ---------------------------------------

    private enum TableAction
    {
        Move,
        Join,
        Split,
    }

    private TableAction _action;

    [ObservableProperty]
    public partial bool IsChoosingTable { get; set; }

    [ObservableProperty]
    public partial string? ChooseTitle { get; set; }

    [ObservableProperty]
    public partial bool ChooseAllowsNewCheck { get; set; }

    [RelayCommand]
    private void StartMove() => StartChoose(TableAction.Move, "Rest_MoveTo");

    [RelayCommand]
    private void StartJoin() => StartChoose(TableAction.Join, "Rest_JoinFrom");

    private void StartChoose(TableAction action, string titleKey)
    {
        if (_order is null)
        {
            return;
        }

        _action = action;
        ChooseTitle = LocalizationManager.Instance[titleKey];
        ChooseAllowsNewCheck = action == TableAction.Split;
        IsChoosingTable = true;
    }

    [RelayCommand]
    private void CancelChoose() => IsChoosingTable = false;

    private async Task ChooseTableAsync(TableTile tile)
    {
        if (_order is null)
        {
            return;
        }

        IsChoosingTable = false;
        var id = _order.Summary.Id;
        var ok = _action switch
        {
            TableAction.Move => await PostAsync(RestaurantApi.Move(id), new MoveOrderRequest(tile.Id)).ConfigureAwait(true),
            TableAction.Join => await PostAsync(RestaurantApi.Merge(id), new MergeOrderRequest(tile.Id, null)).ConfigureAwait(true),
            _ => await SplitToAsync(null, tile.Id).ConfigureAwait(true),
        };
        if (ok && _action == TableAction.Move)
        {
            _tableId = tile.Id;
        }
    }

    [RelayCommand]
    private async Task SplitToNewCheckAsync()
    {
        IsChoosingTable = false;
        await SplitToAsync(null, null).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task JoinCheckAsync(OrderSummaryDto? check) =>
        check is null || _order is null || check.Id == _order.Summary.Id ? Task.CompletedTask
            : PostAsync(RestaurantApi.Merge(_order.Summary.Id), new MergeOrderRequest(null, check.Id));

    [RelayCommand]
    private Task SwitchCheckAsync(OrderSummaryDto? check) => check is null ? Task.CompletedTask : LoadOrderAsync(check.Id);

    // Split: choose quantities per line, then where they go.
    [ObservableProperty]
    public partial bool IsSplitting { get; set; }

    public ObservableCollection<SplitRow> SplitRows { get; } = [];

    [RelayCommand]
    private void StartSplit()
    {
        if (_order is null)
        {
            return;
        }

        SplitRows.ReplaceAll(Sent.Where(l => l.Status != 4).Select(l => new SplitRow(l)));
        IsSplitting = true;
    }

    [RelayCommand]
    private void CancelSplit() => IsSplitting = false;

    [RelayCommand]
    private void SplitChooseTarget()
    {
        if (!SplitRows.Any(r => r.Move > 0))
        {
            Show(LocalizationManager.Instance["Rest_SplitNothing"], error: true);
            return;
        }

        IsSplitting = false;
        StartChoose(TableAction.Split, "Rest_SplitTo");
    }

    private async Task<bool> SplitToAsync(Guid? toOrder, Guid? toTable)
    {
        if (_order is null)
        {
            return false;
        }

        var lines = SplitRows.Where(r => r.Move > 0).Select(r => new SplitLine(r.Line.Id, (decimal)Math.Min(r.Move, (double)r.Line.Qty))).ToList();
        try
        {
            var r = await api.SendJsonAsync<RestaurantResult>(HttpMethod.Post, RestaurantApi.Split(_order.Summary.Id), new SplitOrderRequest(lines, toOrder, toTable)).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                Show(ErrorText(r?.ErrorCode, r?.ErrorMessage), error: true);
                return false;
            }

            Show(LocalizationManager.Instance["Rest_SplitDone"], error: false);
            await LoadFloorAsync().ConfigureAwait(true);
            await LoadOrderAsync(_order.Summary.Id).ConfigureAwait(true);
            return true;
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
            return false;
        }
    }

    // Guests, waiter, customer (takeaway / delivery), note.
    [ObservableProperty]
    public partial bool IsEditing { get; set; }

    [ObservableProperty]
    public partial double EditGuests { get; set; }

    [ObservableProperty]
    public partial OptionItem? EditWaiter { get; set; }

    [ObservableProperty]
    public partial string? EditCustomer { get; set; }

    [ObservableProperty]
    public partial string? EditPhone { get; set; }

    [ObservableProperty]
    public partial string? EditNote { get; set; }

    public ObservableCollection<OptionItem> Waiters { get; } = [];

    public bool IsTakeaway => _orderType != 0;

    [RelayCommand]
    private async Task StartEditAsync()
    {
        try
        {
            var users = await api.GetAsync<List<LoginTile>>(IdentityRoutes.LoginUsers).ConfigureAwait(true) ?? [];
            Waiters.ReplaceAll(users.Select(u => new OptionItem(u.UserId, u.DisplayName)));
        }
        catch (HttpRequestException)
        {
            Waiters.Clear();
        }

        var s = _order?.Summary;
        (EditGuests, EditCustomer, EditPhone, EditNote) = (s?.Guests ?? 0, s?.CustomerName, _order?.CustomerPhone, _order?.Note);
        EditWaiter = Waiters.FirstOrDefault(w => w.Id == s?.WaiterId);
        OnPropertyChanged(nameof(IsTakeaway));
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelEdit() => IsEditing = false;

    [RelayCommand]
    private async Task SaveEditAsync()
    {
        if (_order is null)
        {
            IsEditing = false; // a new order: the values go with the first send
            OrderInfo = string.Join("  ·  ", new[] { EditCustomer, EditPhone }.Where(x => !string.IsNullOrWhiteSpace(x)));
            return;
        }

        if (await PostAsync(RestaurantApi.Update(_order.Summary.Id), new UpdateOrderRequest((int)EditGuests, EditWaiter?.Id, EditCustomer, EditPhone, EditNote), HttpMethod.Put)
            .ConfigureAwait(true))
        {
            IsEditing = false;
        }
    }

    // ---- bill and payment -----------------------------------------------------------------------

    [RelayCommand]
    private async Task PrintBillAsync()
    {
        if (_order is null)
        {
            return;
        }

        try
        {
            var doc = await api.GetAsync<RenderedDocumentDto>(RestaurantApi.Bill(_order.Summary.Id)).ConfigureAwait(true);
            if (doc is not null)
            {
                await printer.PrintAsync(doc, PrintSlots.PosBill, LocalizationManager.Instance["Rest_Bill"]).ConfigureAwait(true);
            }
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [ObservableProperty]
    public partial bool IsPaying { get; set; }

    public ObservableCollection<PaymentMethodDto> Methods { get; } = [];

    public ObservableCollection<PaymentRow> Payments { get; } = [];

    public ObservableCollection<decimal> QuickAmounts { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PayMethodNeedsReference))]
    public partial PaymentMethodDto? PayMethod { get; set; }

    public bool PayMethodNeedsReference => PayMethod?.NeedsReference ?? false;

    [ObservableProperty]
    public partial double PayAmount { get; set; }

    [ObservableProperty]
    public partial string? PayReference { get; set; }

    [ObservableProperty]
    public partial double Tip { get; set; }

    [ObservableProperty]
    public partial string? DueText { get; set; }

    [ObservableProperty]
    public partial string? RemainingText { get; set; }

    private decimal _due;

    [RelayCommand]
    private async Task StartPayAsync()
    {
        if (_order is null)
        {
            return;
        }

        if (New.Count > 0)
        {
            Show(LocalizationManager.Instance["Rest_SendFirst"], error: true);
            return;
        }

        try
        {
            Methods.ReplaceAll((await api.GetAsync<List<PaymentMethodDto>>(SalesApi.PaymentMethods).ConfigureAwait(true) ?? []).Where(m => m.Kind != 4));
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
            return;
        }

        await LoadPayChoicesAsync().ConfigureAwait(true);
        Payments.Clear();
        Tip = 0;
        PayMethod = Methods.FirstOrDefault();
        UpdateDue();
        PayAmount = (double)_due;
        IsPaying = true;
    }

    partial void OnTipChanged(double value) => UpdateDue();

    private void UpdateDue()
    {
        var t = LocalizationManager.Instance;
        var subtotal = _order is null ? 0 : _order.Lines.Where(l => l.Status != 4).Sum(l => l.Total);
        _due = _order is null ? 0 : subtotal - DiscountAmount(subtotal) + (NeedsPayment ? (decimal)Tip : 0);
        DueText = PosViewModel.Money(_due);
        var left = _due - Payments.Sum(p => p.Amount);
        RemainingText = left > 0 ? $"{t["Pos_Remaining"]} {PosViewModel.Money(left)}" : $"{t["Pos_Change"]} {PosViewModel.Money(-left)}";
        QuickAmounts.ReplaceAll(new[] { left, Math.Ceiling(left / 100) * 100, Math.Ceiling(left / 500) * 500, Math.Ceiling(left / 1000) * 1000 }
            .Where(a => a > 0).Distinct().Take(4));
    }

    [RelayCommand]
    private void ChooseMethod(PaymentMethodDto? m) => PayMethod = m;

    [RelayCommand]
    private void QuickAmount(decimal amount)
    {
        PayAmount = (double)amount;
        AddPayment();
    }

    [RelayCommand]
    private void AddPayment()
    {
        if (PayMethod is null || PayAmount <= 0)
        {
            return;
        }

        Payments.Add(new PaymentRow(PayMethod, (decimal)PayAmount, string.IsNullOrWhiteSpace(PayReference) ? null : PayReference.Trim()));
        PayReference = null;
        UpdateDue();
        PayAmount = Math.Max(0, (double)(_due - Payments.Sum(p => p.Amount)));
    }

    [RelayCommand]
    private void RemovePayment(PaymentRow? p)
    {
        if (p is not null)
        {
            Payments.Remove(p);
            UpdateDue();
        }
    }

    [RelayCommand]
    private void ClosePayment() => IsPaying = false;

    [RelayCommand]
    private async Task ConfirmPaymentAsync()
    {
        if (_order is null)
        {
            return;
        }

        var t = LocalizationManager.Instance;
        var docType = PayDocumentType?.Value ?? 0;
        if (NeedsPayment)
        {
            if (Payments.Count == 0 && PayAmount > 0)
            {
                AddPayment();
            }

            if (Payments.Sum(p => p.Amount) < _due)
            {
                Show(RemainingText ?? string.Empty, error: true);
                return;
            }
        }
        else if (docType == 1 && PayCustomer is null or { IsWalkIn: true })
        {
            Show(t["Rest_CreditNeedsCustomer"], error: true);
            return;
        }

        var subtotal = _order.Lines.Where(l => l.Status != 4).Sum(l => l.Total);
        var discount = DiscountAmount(subtotal);
        var payments = NeedsPayment ? Payments.Select(p => new PosPaymentRequest(p.Method.Id, p.Amount, p.Reference)).ToList() : [];
        var customerId = docType == 1 || IssueInvoice ? PayCustomer?.Id : null;

        var approvalsGiven = new List<ApprovalRef>();
        var clientId = Guid.NewGuid();
        IsBusy = true;
        try
        {
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var result = await api.SendJsonAsync<PosSaleResult>(HttpMethod.Post, RestaurantApi.Pay(_order.Summary.Id), new PayOrderRequest(clientId, docType, customerId,
                    discount, NeedsPayment ? (decimal)Tip : 0, payments, approvalsGiven)).ConfigureAwait(true);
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

                if (result is not { Success: true, Id: { } saleId })
                {
                    Show(ErrorText(result?.ErrorCode, result?.ErrorMessage), error: true);
                    return;
                }

                IsPaying = false;
                Show(result.Change > 0
                    ? string.Format(t.Culture, t["Pos_DoneChange"], result.Number, PosViewModel.Money(result.Total), PosViewModel.Money(result.Change))
                    : string.Format(t.Culture, t["Pos_Done"], result.Number, PosViewModel.Money(result.Total)), error: false);
                await PrintReceiptAsync(saleId).ConfigureAwait(true);
                if (IssueInvoice && docType == 0)
                {
                    await IssueInvoiceAsync(saleId).ConfigureAwait(true);
                }

                DiscountValue = 0;
                await BackToFloorAsync().ConfigureAwait(true);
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

    private async Task PrintReceiptAsync(Guid saleId)
    {
        var doc = await api.GetAsync<RenderedDocumentDto>(SalesApi.Receipt(saleId, false)).ConfigureAwait(true);
        if (doc is not null && !await printer.AutoPrintAsync(doc, PrintSlots.PosReceipt, LocalizationManager.Instance["Pos_Receipt"]).ConfigureAwait(true))
        {
            await printer.PrintAsync(doc, PrintSlots.PosReceipt, LocalizationManager.Instance["Pos_Receipt"]).ConfigureAwait(true);
        }
    }

    // ---- helpers --------------------------------------------------------------------------------

    private async Task<bool> PostAsync(string route, object body, HttpMethod? method = null)
    {
        try
        {
            var r = await api.SendJsonAsync<RestaurantResult>(method ?? HttpMethod.Post, route, body).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                Show(ErrorText(r?.ErrorCode, r?.ErrorMessage), error: true);
                return false;
            }

            Message = null;
            await LoadFloorAsync().ConfigureAwait(true);
            if (_order is not null)
            {
                await LoadOrderAsync(r.OrderId ?? _order.Summary.Id).ConfigureAwait(true);
            }

            return true;
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
            return false;
        }
    }

    // ---- close table (erp-saas: manager / emergency) --------------------------------------------

    /// <summary>Close table: only for a dine-in check with nothing left to bill (Cashier / Manager).</summary>
    public bool CanCloseTable => HasOrder && _order!.Summary.TableId is not null && api.Can(RestaurantPermissions.TableClose);

    [RelayCommand]
    private async Task CloseTableAsync()
    {
        if (_order is null)
        {
            return;
        }

        var t = LocalizationManager.Instance;
        if (System.Windows.MessageBox.Show(t["Rest_CloseTableConfirm"], t["Rest_CloseTable"], System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            var (result, _) = await api.SendActionAsync<RestaurantResult>(HttpMethod.Post, RestaurantApi.Close(_order.Summary.Id), new { }, null).ConfigureAwait(true);
            if (result is not { Success: true })
            {
                Show(ErrorText(result?.ErrorCode, result?.ErrorMessage), error: true);
                return;
            }

            await BackToFloorAsync().ConfigureAwait(true);
            Show(t["Rest_TableClosed"], error: false);
        }
        catch (HttpRequestException)
        {
            Show(t["Server_Unreachable"], error: true);
        }
    }

    private static string ErrorText(string? code, string? message)
    {
        var t = LocalizationManager.Instance;
        var key = t["PosErr_" + (code ?? "failed").Replace('.', '_')];
        return key.StartsWith('[') ? message ?? t["Common_Error"] : key;
    }

    private void Show(string t, bool error) => (Message, MessageIsError) = (t, error);
}

/// <summary>A table on the map: free, occupied (total, guests, waiter, time) or with dishes ready.</summary>
public sealed class TableTile(FloorTableDto table)
{
    public FloorTableDto Table { get; } = table;

    public Guid Id => Table.Id;

    public string Name => Table.Name;

    public bool IsFree => Table.Orders.Count == 0;

    /// <summary>Floor layout: one grid unit is 40 px.</summary>
    public const double Grid = 40;

    public bool IsPlaced => Table.PosX is not null && Table.PosY is not null;

    public double Left => (Table.PosX ?? 0) * Grid;

    public double Top => (Table.PosY ?? 0) * Grid;

    public double PxWidth => Math.Max(1, Table.Width) * Grid - 6;

    public double PxHeight => Math.Max(1, Table.Height) * Grid - 6;

    public System.Windows.CornerRadius Corners => Table.Shape == 1 ? new System.Windows.CornerRadius(Math.Min(PxWidth, PxHeight) / 2) : new System.Windows.CornerRadius(10);

    public bool HasReady => Table.Orders.Any(o => o.ReadyCount > 0);

    /// <summary>0 free, 1 occupied, 2 dishes ready to serve.</summary>
    public int State => IsFree ? 0 : HasReady ? 2 : 1;

    public string Line1 => IsFree
        ? string.Format(LocalizationManager.Instance.Culture, LocalizationManager.Instance["Rest_Seats"], Table.Seats)
        : PosViewModel.Money(Table.Orders.Sum(o => o.Total));

    public string Line2 => IsFree ? LocalizationManager.Instance["Rest_Free"]
        : string.Join(" · ", new[]
        {
            Table.Orders.Count > 1 ? string.Format(LocalizationManager.Instance.Culture, LocalizationManager.Instance["Rest_ChecksN"], Table.Orders.Count) : null,
            Table.Orders[0].Waiter,
            $"{(int)(DateTime.UtcNow - Table.Orders.Min(o => o.OpenedAtUtc)).TotalMinutes} min",
        }.Where(x => !string.IsNullOrEmpty(x)));
}

/// <summary>A line already sent: kitchen status, serve when ready, void.</summary>
public sealed class SentLineRow(OrderLineDto line)
{
    public Guid Id => line.Id;

    public OrderLineDto Line => line;

    public string Description => line.Description;

    public decimal Qty => line.Qty;

    public int Status => line.Status;

    public string QtyText => line.Qty.ToString("0.###", LocalizationManager.Instance.Culture);

    public string AmountText => line.Status == 4 ? string.Empty : PosViewModel.Money(line.Total);

    public string StatusText => LocalizationManager.Instance["Rest_Line_" + line.Status] + (line.Status == 4 && line.VoidReason is { } r ? $" — {r}" : string.Empty);

    public string? NoteText => line.Note is { } n ? $"» {n}" : null;

    public bool CanServe => line.Status == 2;

    public bool CanVoid => line.Status != 4;
}

/// <summary>A line not sent yet.</summary>
public sealed partial class NewLine(PosProductDto product, PosVariantDto? variant, IReadOnlyList<ChosenOption>? options, string? optionsText, Action changed) : ObservableObject
{
    public PosProductDto Product { get; } = product;

    public PosVariantDto? Variant { get; } = variant;

    public IReadOnlyList<ChosenOption>? Options { get; } = options;

    public string? OptionsText { get; } = optionsText;

    public string Name => Variant is null ? Product.Name : $"{Product.Name} · {Variant.Label}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Amount), nameof(AmountText), nameof(QtyText))]
    public partial decimal Qty { get; set; }

    /// <summary>Note for the kitchen ("no onion").</summary>
    [ObservableProperty]
    public partial string? Note { get; set; }

    /// <summary>Catalogue price as a guide; the server prices it when sent.</summary>
    public decimal Amount => Qty * (Variant?.Price ?? Product.Price);

    public string AmountText => PosViewModel.Money(Amount);

    public string QtyText => Qty.ToString("0.###", LocalizationManager.Instance.Culture);

    partial void OnQtyChanged(decimal value) => changed();
}

public sealed partial class SplitRow(SentLineRow line) : ObservableObject
{
    public SentLineRow Line { get; } = line;

    [ObservableProperty]
    public partial double Move { get; set; }
}

public partial class RestaurantView
{
    public RestaurantView() => InitializeComponent();
}
