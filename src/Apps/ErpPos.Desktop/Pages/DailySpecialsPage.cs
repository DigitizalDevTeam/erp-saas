using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Inventory.Contracts;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Daily specials (erp-saas "Daily Specials"): the plates of the day of a week, a new special from a menu dish,
/// and a dish made up on the spot for a guest (its ingredients entered here, sellable at once).
/// </summary>
public sealed partial class DailySpecialsViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    private static LocalizationManager T => LocalizationManager.Instance;

    public ObservableCollection<SpecialRow> Specials { get; } = [];

    public ObservableCollection<ProductSummary> Dishes { get; } = [];

    public ObservableCollection<ProductSummary> Ingredients { get; } = [];

    public ObservableCollection<OptionItem> Units { get; } = [];

    public ObservableCollection<SpotLine> SpotLines { get; } = [];

    public IReadOnlyList<OptionItem> Zones { get; } = [new(null, "Zone_0", 0), new(null, "Zone_1", 1), new(null, "Zone_2", 2)];

    private List<TaxDto> _taxes = [];

    /// <summary>Monday of the week shown.</summary>
    [ObservableProperty]
    public partial DateTime WeekStart { get; set; } = Monday(DateTime.Today);

    [ObservableProperty]
    public partial string? WeekText { get; set; }

    // From a menu dish
    [ObservableProperty]
    public partial DateTime DishDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial ProductSummary? Dish { get; set; }

    [ObservableProperty]
    public partial double DishPrice { get; set; }

    [ObservableProperty]
    public partial double DishPortions { get; set; } = 20;

    [ObservableProperty]
    public partial string? DishNote { get; set; }

    // On the spot
    [ObservableProperty]
    public partial DateTime SpotDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? SpotName { get; set; }

    [ObservableProperty]
    public partial double SpotPrice { get; set; }

    [ObservableProperty]
    public partial OptionItem? SpotZone { get; set; }

    [ObservableProperty]
    public partial ProductSummary? SpotIngredient { get; set; }

    [ObservableProperty]
    public partial string? SpotNote { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    private static DateTime Monday(DateTime d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7)).Date;

    public void OnActivated()
    {
        SpotZone ??= Zones[1];
        LoadCommand.Execute(null);
    }

    partial void OnDishChanged(ProductSummary? value)
    {
        if (value is not null)
        {
            DishPrice = (double)value.SalePrice;
        }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            if (Dishes.Count == 0)
            {
                var products = (await api.GetAsync<List<ProductSummary>>(InventoryApi.Products).ConfigureAwait(true) ?? []).Where(p => p.IsActive).OrderBy(p => p.Name).ToList();
                Dishes.ReplaceAll(products.Where(p => p.ShowOnPos && p.Kind is 0 or 3 or 4));
                Ingredients.ReplaceAll(products.Where(p => p.TrackStock));
                Units.ReplaceAll((await api.GetAsync<List<UnitDto>>(InventoryApi.Units).ConfigureAwait(true) ?? []).Where(u => u.IsActive)
                    .Select(u => new OptionItem(u.Id, u.Symbol)));
                _taxes = (await api.GetAsync<List<TaxDto>>(SettingsApi.Taxes).ConfigureAwait(true) ?? []).Where(t => t.IsActive).ToList();
            }

            var end = WeekStart.AddDays(6);
            WeekText = $"{WeekStart.ToString("d MMM", T.Culture)} – {end.ToString("d MMM yyyy", T.Culture)}";
            var list = await api.GetAsync<List<DailySpecialDto>>($"{DailySpecialApi.Specials}?from={WeekStart:yyyy-MM-dd}&to={end:yyyy-MM-dd}").ConfigureAwait(true) ?? [];
            Specials.ReplaceAll(list.Select(s => new SpecialRow(s, s.Date.ToString("ddd d MMM", T.Culture), T["SpecialKind_" + s.Kind.ToString(CultureInfo.InvariantCulture)],
                T[s.Status == 0 ? (s.Date < DateOnly.FromDateTime(DateTime.Today) ? "Special_Expired" : "Special_Active") : "Special_Cancelled"])));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private Task PreviousWeekAsync()
    {
        WeekStart = WeekStart.AddDays(-7);
        return LoadAsync();
    }

    [RelayCommand]
    private Task NextWeekAsync()
    {
        WeekStart = WeekStart.AddDays(7);
        return LoadAsync();
    }

    [RelayCommand]
    private async Task AddFromDishAsync()
    {
        if (Dish is null)
        {
            Show(T["Special_ChooseDish"], error: true);
            return;
        }

        await RunAsync(DailySpecialApi.Specials, new CreateSpecialRequest(DateOnly.FromDateTime(DishDate), Dish.Id, (decimal)DishPrice, (decimal)DishPortions, DishNote))
            .ConfigureAwait(true);
        DishNote = null;
    }

    [RelayCommand]
    private void AddSpotLine()
    {
        if (SpotIngredient is { } p && SpotLines.All(l => l.Product.Id != p.Id))
        {
            SpotLines.Add(new SpotLine(p, Units.FirstOrDefault(u => u.Id == p.BaseUnitId) ?? Units.FirstOrDefault()));
        }
    }

    [RelayCommand]
    private void RemoveSpotLine(SpotLine? line)
    {
        if (line is not null)
        {
            SpotLines.Remove(line);
        }
    }

    [RelayCommand]
    private async Task AddOnTheSpotAsync()
    {
        var unit = Units.FirstOrDefault(u => string.Equals(u.Text, "un", StringComparison.OrdinalIgnoreCase)) ?? Units.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(SpotName) || unit?.Id is not { } unitId || SpotLines.Count == 0)
        {
            Show(T["Special_SpotIncomplete"], error: true);
            return;
        }

        var vat = _taxes.OrderByDescending(t => t.RatePercent).Select(t => t.Id).Take(1).ToList();
        var ok = await RunAsync(DailySpecialApi.OnTheSpot, new CreateOnTheSpotRequest(DateOnly.FromDateTime(SpotDate), SpotName.Trim(), (decimal)SpotPrice, 1, unitId, null,
            SpotZone?.Value ?? 1, vat, SpotLines.Select(l => new SpecialIngredient(l.Product.Id, (decimal)l.Qty, l.Unit?.Id ?? unitId)).ToList(), SpotNote)).ConfigureAwait(true);
        if (ok)
        {
            (SpotName, SpotPrice, SpotNote) = (null, 0, null);
            SpotLines.Clear();
        }
    }

    [RelayCommand]
    private Task CancelSpecialAsync(SpecialRow? row) =>
        row is null ? Task.CompletedTask : RunAsync(DailySpecialApi.Cancel(row.Special.Id), new { });

    private async Task<bool> RunAsync(string route, object body)
    {
        try
        {
            var r = await api.SendJsonAsync<InventoryResult>(HttpMethod.Post, route, body).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                Show(r?.ErrorMessage ?? T["Common_Error"], error: true);
                return false;
            }

            Show(T["Users_Saved"], error: false);
            await LoadAsync().ConfigureAwait(true);
            return true;
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
            return false;
        }
    }

    private void Show(string text, bool error) => (Message, MessageIsError) = (text, error);
}

public sealed record SpecialRow(DailySpecialDto Special, string Day, string Kind, string Status)
{
    public bool CanCancel => Special.Status == 0;
}

/// <summary>One ingredient of a dish made up on the spot.</summary>
public sealed partial class SpotLine(ProductSummary product, OptionItem? unit) : ObservableObject
{
    public ProductSummary Product { get; } = product;

    [ObservableProperty]
    public partial double Qty { get; set; } = 1;

    [ObservableProperty]
    public partial OptionItem? Unit { get; set; } = unit;
}

public partial class DailySpecialsView
{
    public DailySpecialsView() => InitializeComponent();
}
