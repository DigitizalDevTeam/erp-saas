using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;
using ErpPos.Inventory.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>Kitchen production: orders that turn ingredients into prepared items, the plan by expected guests, and the production report.</summary>
public sealed partial class ProductionViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    private static LocalizationManager T => LocalizationManager.Instance;

    public ObservableCollection<ProductionOrderDto> Orders { get; } = [];

    public ObservableCollection<ProductionIngredientDto> Ingredients { get; } = [];

    public ObservableCollection<ProductSummary> Products { get; } = [];

    public ObservableCollection<OptionItem> Warehouses { get; } = [];

    public ObservableCollection<PlanLineRow> PlanLines { get; } = [];

    public ObservableCollection<ProductionReportRowDto> Report { get; } = [];

    public bool CanManage => api.PermissionLevel(ProductionPermissions.Manage) != PermissionMode.None;

    [ObservableProperty]
    public partial DateTime From { get; set; } = DateTime.Today.AddDays(-7);

    [ObservableProperty]
    public partial DateTime To { get; set; } = DateTime.Today.AddDays(7);

    [ObservableProperty]
    public partial OptionItem? Warehouse { get; set; }

    [ObservableProperty]
    public partial ProductSummary? NewProduct { get; set; }

    [ObservableProperty]
    public partial decimal NewQty { get; set; } = 1;

    [ObservableProperty]
    public partial DateTime NewDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial ProductionOrderDto? Selected { get; set; }

    [ObservableProperty]
    public partial decimal ProducedQty { get; set; }

    [ObservableProperty]
    public partial string? LotNo { get; set; }

    [ObservableProperty]
    public partial DateTime? ExpiryDate { get; set; }

    [ObservableProperty]
    public partial DateTime PlanDate { get; set; } = DateTime.Today.AddDays(1);

    [ObservableProperty]
    public partial int ExpectedGuests { get; set; }

    [ObservableProperty]
    public partial string? PlanNote { get; set; }

    [ObservableProperty]
    public partial Guid? PlanId { get; set; }

    [ObservableProperty]
    public partial string? PlanStatus { get; set; }

    [ObservableProperty]
    public partial ProductSummary? PlanProduct { get; set; }

    [ObservableProperty]
    public partial DateTime ReportFrom { get; set; } = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    [ObservableProperty]
    public partial DateTime ReportTo { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated()
    {
        OnPropertyChanged(nameof(CanManage));
        LoadCommand.Execute(null);
    }

    partial void OnSelectedChanged(ProductionOrderDto? value)
    {
        Ingredients.Clear();
        if (value is null)
        {
            return;
        }

        value.Ingredients.ToList().ForEach(Ingredients.Add);
        (ProducedQty, LotNo, ExpiryDate) = (value.Status == 2 ? value.ProducedQty : value.PlannedQty, value.LotNo, value.ExpiryDate?.ToDateTime(TimeOnly.MinValue));
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            if (Warehouses.Count == 0)
            {
                foreach (var w in await api.GetAsync<List<UserWarehouseDto>>(InventoryApi.MyWarehouses).ConfigureAwait(true) ?? [])
                {
                    Warehouses.Add(new OptionItem(w.WarehouseId, w.WarehouseName));
                }

                Warehouse ??= Warehouses.FirstOrDefault();
                Products.ReplaceAll((await api.GetAsync<List<ProductSummary>>(InventoryApi.Products).ConfigureAwait(true) ?? [])
                    .Where(p => p.TrackStock && p.IsActive).OrderBy(p => p.Name));
            }

            var keep = Selected?.Id;
            var list = await api.GetAsync<List<ProductionOrderDto>>($"{ProductionApi.Orders}?from={From:yyyy-MM-dd}&to={To:yyyy-MM-dd}").ConfigureAwait(true) ?? [];
            Orders.ReplaceAll(list);
            Selected = Orders.FirstOrDefault(o => o.Id == keep);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (NewProduct is null || Warehouse?.Id is not { } wh || NewQty <= 0)
        {
            Show(T["Prod_ChooseItem"], error: true);
            return;
        }

        await RunAsync(ProductionApi.Orders, new CreateProductionOrderRequest(NewProduct.Id, null, NewQty, wh, DateOnly.FromDateTime(NewDate), null), "Prod_Created")
            .ConfigureAwait(true);
    }

    [RelayCommand]
    private Task StartAsync() => Selected is { } o ? RunAsync(ProductionApi.Start(o.Id), new { }, "Prod_Started") : Task.CompletedTask;

    [RelayCommand]
    private Task CompleteAsync() => Selected is { } o
        ? RunAsync(ProductionApi.Complete(o.Id), new CompleteProductionRequest(ProducedQty, LotNo,
            ExpiryDate is { } e ? DateOnly.FromDateTime(e) : null), "Prod_Completed")
        : Task.CompletedTask;

    [RelayCommand]
    private Task CancelAsync() => Selected is { } o ? RunAsync(ProductionApi.Cancel(o.Id), new { }, "Prod_Cancelled") : Task.CompletedTask;

    [RelayCommand]
    private async Task SheetAsync()
    {
        if (Selected is { } o && await Printing.DocumentPreview.ShowAsync(api, ProductionApi.Sheet(o.Id), "Prod_Sheet",
                ErpPos.Settings.Contracts.PrintSlots.Inventory).ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    private async Task RunAsync(string route, object body, string okKey)
    {
        try
        {
            var r = await api.SendJsonAsync<InventoryResult>(HttpMethod.Post, route, body).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                Show(r?.ErrorMessage ?? T["Common_Error"], error: true);
                return;
            }

            Show(T[okKey], error: false);
            await LoadAsync().ConfigureAwait(true);
            if (r.Id is { } id && Orders.FirstOrDefault(x => x.Id == id) is { } created)
            {
                Selected = created;
            }
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    // ---- plan -------------------------------------------------------------------------------

    [RelayCommand]
    private async Task LoadPlanAsync()
    {
        if (Warehouse?.Id is not { } wh)
        {
            return;
        }

        try
        {
            var plan = await api.GetAsync<ProductionPlanDto>($"{ProductionApi.Plans}?date={PlanDate:yyyy-MM-dd}&warehouseId={wh}").ConfigureAwait(true);
            PlanLines.Clear();
            (PlanId, ExpectedGuests, PlanNote) = (plan?.Id, plan?.ExpectedGuests ?? 0, plan?.Note);
            plan?.Lines.ToList().ForEach(l => PlanLines.Add(new PlanLineRow(l.ProductId, l.Product) { PerGuest = l.PerGuest, Extra = l.Extra }));
            Recalculate();
            PlanStatus = plan is null ? T["Prod_PlanNew"] : string.Format(T.Culture, T["Prod_PlanOrders"], plan.OrdersCreated);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void AddPlanLine()
    {
        if (PlanProduct is { } p && PlanLines.All(l => l.ProductId != p.Id))
        {
            PlanLines.Add(new PlanLineRow(p.Id, p.Name));
            Recalculate();
        }
    }

    [RelayCommand]
    private void RemovePlanLine(PlanLineRow? row)
    {
        if (row is not null)
        {
            PlanLines.Remove(row);
        }
    }

    [RelayCommand]
    private void Recalculate()
    {
        foreach (var l in PlanLines)
        {
            l.Qty = Math.Round((ExpectedGuests * l.PerGuest) + l.Extra, 3);
        }
    }

    partial void OnExpectedGuestsChanged(int value) => Recalculate();

    [RelayCommand]
    private async Task SavePlanAsync()
    {
        if (Warehouse?.Id is not { } wh)
        {
            return;
        }

        try
        {
            var r = await api.SendJsonAsync<InventoryResult>(HttpMethod.Put, ProductionApi.Plans, new SaveProductionPlanRequest(DateOnly.FromDateTime(PlanDate), wh,
                ExpectedGuests, PlanNote, PlanLines.Select(l => new SavePlanLine(l.ProductId, l.PerGuest, l.Extra)).ToList())).ConfigureAwait(true);
            Show(r is { Success: true } ? T["Prod_PlanSaved"] : r?.ErrorMessage ?? T["Common_Error"], r is not { Success: true });
            await LoadPlanAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task CreatePlanOrdersAsync()
    {
        await SavePlanAsync().ConfigureAwait(true);
        if (PlanId is not { } id)
        {
            return;
        }

        try
        {
            var r = await api.SendJsonAsync<InventoryResult>(HttpMethod.Post, ProductionApi.CreateOrders(id), new { }).ConfigureAwait(true);
            Show(r is { Success: true } ? T["Prod_PlanOrdersMade"] : r?.ErrorMessage ?? T["Common_Error"], r is not { Success: true });
            await LoadPlanAsync().ConfigureAwait(true);
            await LoadAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    // ---- report -----------------------------------------------------------------------------

    [RelayCommand]
    private async Task LoadReportAsync()
    {
        try
        {
            Report.ReplaceAll(await api.GetAsync<List<ProductionReportRowDto>>($"{ProductionApi.Report}?from={ReportFrom:yyyy-MM-dd}&to={ReportTo:yyyy-MM-dd}")
                .ConfigureAwait(true) ?? []);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    private void Show(string text, bool error) => (Message, MessageIsError) = (text, error);
}

/// <summary>One item of the production plan: portions per guest plus a fixed extra.</summary>
public sealed partial class PlanLineRow(Guid productId, string product) : ObservableObject
{
    public Guid ProductId { get; } = productId;

    public string Product { get; } = product;

    [ObservableProperty]
    public partial decimal PerGuest { get; set; }

    [ObservableProperty]
    public partial decimal Extra { get; set; }

    [ObservableProperty]
    public partial decimal Qty { get; set; }
}

public partial class ProductionView
{
    public ProductionView() => InitializeComponent();

    /// <summary>Refreshes the planned quantities once a per-guest or extra cell is committed.</summary>
    private void OnPlanCellEdited(object sender, System.Windows.Controls.DataGridCellEditEndingEventArgs e) =>
        Dispatcher.BeginInvoke(() => (DataContext as ProductionViewModel)?.RecalculateCommand.Execute(null), System.Windows.Threading.DispatcherPriority.Background);
}
