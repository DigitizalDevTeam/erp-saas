using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Inventory.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Buffet events (erp-saas Buffet Events): plan the items for the expected covers, prepare (recipe lines are made
/// through production orders), and close after service with used / leftover / waste per line.
/// </summary>
public sealed partial class BuffetViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    private static LocalizationManager T => LocalizationManager.Instance;

    public ObservableCollection<BuffetRow> Events { get; } = [];

    public ObservableCollection<BuffetLineRow> Lines { get; } = [];

    public ObservableCollection<ProductSummary> Products { get; } = [];

    public ObservableCollection<OptionItem> Warehouses { get; } = [];

    private Guid? _id;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDraft), nameof(IsPrepared), nameof(StatusText))]
    public partial int Status { get; set; }

    public bool IsDraft => Status == 0;

    public bool IsPrepared => Status == 1;

    public string StatusText => _id is null ? T["Buffet_New"] : T["BuffetStatus_" + Status.ToString(CultureInfo.InvariantCulture)];

    [ObservableProperty]
    public partial BuffetRow? Selected { get; set; }

    [ObservableProperty]
    public partial string? Number { get; set; }

    [ObservableProperty]
    public partial DateTime Date { get; set; } = DateTime.Today.AddDays(1);

    [ObservableProperty]
    public partial string? MealService { get; set; }

    [ObservableProperty]
    public partial OptionItem? Warehouse { get; set; }

    [ObservableProperty]
    public partial double Covers { get; set; } = 50;

    [ObservableProperty]
    public partial double PricePerCover { get; set; }

    [ObservableProperty]
    public partial string? Note { get; set; }

    [ObservableProperty]
    public partial string? FoodSafetyNote { get; set; }

    [ObservableProperty]
    public partial ProductSummary? NewItem { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated() => LoadCommand.Execute(null);

    partial void OnSelectedChanged(BuffetRow? value)
    {
        if (value is not null)
        {
            Open(value.Event);
        }
    }

    partial void OnCoversChanged(double value)
    {
        foreach (var l in Lines)
        {
            l.Recalc((decimal)value);
        }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            if (Products.Count == 0)
            {
                Products.ReplaceAll((await api.GetAsync<List<ProductSummary>>(InventoryApi.Products).ConfigureAwait(true) ?? [])
                    .Where(p => p.IsActive && p.TrackStock).OrderBy(p => p.Name));
                foreach (var w in await api.GetAsync<List<UserWarehouseDto>>(InventoryApi.MyWarehouses).ConfigureAwait(true) ?? [])
                {
                    Warehouses.Add(new OptionItem(w.WarehouseId, w.WarehouseName));
                }

                Warehouse ??= Warehouses.FirstOrDefault();
            }

            var keep = _id;
            var list = await api.GetAsync<List<BuffetDto>>(BuffetApi.Events).ConfigureAwait(true) ?? [];
            Events.ReplaceAll(list.Select(e => new BuffetRow(e, e.Date.ToString("ddd d MMM", T.Culture), T["BuffetStatus_" + e.Status.ToString(CultureInfo.InvariantCulture)])));
            if (keep is { } k && Events.FirstOrDefault(e => e.Event.Id == k) is { } again)
            {
                Open(again.Event);
            }
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    private void Open(BuffetDto e)
    {
        _id = e.Id;
        (Number, Date, MealService, Covers, PricePerCover, Note, FoodSafetyNote) =
            (e.Number, e.Date.ToDateTime(TimeOnly.MinValue), e.MealService, e.Covers, (double)e.PricePerCover, e.Note, e.FoodSafetyNote);
        Warehouse = Warehouses.FirstOrDefault(w => w.Id == e.WarehouseId) ?? Warehouse;
        Lines.ReplaceAll(e.Lines.Select(l => new BuffetLineRow(l.ProductId, l.Product, l.Unit, l.Made)
        {
            Id = l.Id, PerCover = (double)l.PerCover, Qty = (double)l.PlannedQty, Planned = l.PlannedQty,
            Used = (double)(e.Status == 1 ? l.PlannedQty : l.UsedQty), Leftover = (double)l.LeftoverQty, Waste = (double)l.WasteQty,
        }));
        Status = e.Status;
        OnPropertyChanged(nameof(StatusText));
    }

    [RelayCommand]
    private void New()
    {
        _id = null;
        Selected = null;
        (Number, Date, MealService, Covers, PricePerCover, Note, FoodSafetyNote) = (null, DateTime.Today.AddDays(1), null, 50, 0, null, null);
        Lines.Clear();
        Status = 0;
        OnPropertyChanged(nameof(StatusText));
    }

    [RelayCommand]
    private void AddLine()
    {
        if (NewItem is { } p && Lines.All(l => l.ProductId != p.Id))
        {
            var row = new BuffetLineRow(p.Id, p.Name, p.BaseUnit, false) { PerCover = 1 };
            row.Recalc((decimal)Covers);
            Lines.Add(row);
        }
    }

    [RelayCommand]
    private void RemoveLine(BuffetLineRow? row)
    {
        if (row is not null && IsDraft)
        {
            Lines.Remove(row);
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Warehouse?.Id is not { } wh)
        {
            return;
        }

        var request = new SaveBuffetRequest(DateOnly.FromDateTime(Date), MealService, wh, (int)Covers, (decimal)PricePerCover, Note,
            Lines.Select(l => new SaveBuffetLine(l.ProductId, (decimal)l.PerCover, (decimal)l.Qty)).ToList());
        try
        {
            var r = await api.SendJsonAsync<InventoryResult>(_id is null ? HttpMethod.Post : HttpMethod.Put, _id is { } id ? BuffetApi.Event(id) : BuffetApi.Events, request)
                .ConfigureAwait(true);
            if (Done(r, "Users_Saved"))
            {
                _id = r!.Id;
                await LoadAsync().ConfigureAwait(true);
            }
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private Task PrepareAsync() => _id is { } id ? PostAsync(BuffetApi.Prepare(id), new { }, "Buffet_Prepared") : Task.CompletedTask;

    [RelayCommand]
    private Task CancelAsync() => _id is { } id ? PostAsync(BuffetApi.Cancel(id), new { }, "Buffet_Cancelled") : Task.CompletedTask;

    [RelayCommand]
    private Task CloseAsync() => _id is { } id
        ? PostAsync(BuffetApi.Close(id), new CloseBuffetRequest(Lines.Select(l => new CloseBuffetLine(l.Id, (decimal)l.Used, (decimal)l.Leftover, (decimal)l.Waste)).ToList(),
            FoodSafetyNote), "Buffet_Closed")
        : Task.CompletedTask;

    private async Task PostAsync(string route, object body, string okKey)
    {
        try
        {
            if (Done(await api.SendJsonAsync<InventoryResult>(HttpMethod.Post, route, body).ConfigureAwait(true), okKey))
            {
                await LoadAsync().ConfigureAwait(true);
            }
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    private bool Done(InventoryResult? r, string okKey)
    {
        if (r is { Success: true })
        {
            Show(T[okKey], error: false);
            return true;
        }

        Show(r?.ErrorMessage ?? T["Common_Error"], error: true);
        return false;
    }

    private void Show(string text, bool error) => (Message, MessageIsError) = (text, error);
}

public sealed record BuffetRow(BuffetDto Event, string Day, string Status);

/// <summary>One buffet item: planned per cover (or a quantity), then used / leftover / waste at closing.</summary>
public sealed partial class BuffetLineRow(Guid productId, string product, string unit, bool made) : ObservableObject
{
    public Guid Id { get; init; }

    public Guid ProductId { get; } = productId;

    public string Product { get; } = product;

    public string Unit { get; } = unit;

    /// <summary>Made by a production order (has a recipe); otherwise served from stock as it is.</summary>
    public bool Made { get; } = made;

    public decimal Planned { get; init; }

    [ObservableProperty]
    public partial double PerCover { get; set; }

    [ObservableProperty]
    public partial double Qty { get; set; }

    [ObservableProperty]
    public partial double Used { get; set; }

    [ObservableProperty]
    public partial double Leftover { get; set; }

    [ObservableProperty]
    public partial double Waste { get; set; }

    public void Recalc(decimal covers)
    {
        if (PerCover > 0)
        {
            Qty = (double)Math.Round((decimal)PerCover * covers, 3);
        }
    }
}

public partial class BuffetView
{
    public BuffetView() => InitializeComponent();
}
