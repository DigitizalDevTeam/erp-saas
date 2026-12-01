using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Inventory.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>Kitchen cost control (erp-saas "Cost Control"): food cost per dish, its band, and the alerts.</summary>
public sealed partial class CostControlViewModel(IdentityApi api) : ObservableObject, IPageActivated, INavTarget
{
    private static LocalizationManager T => LocalizationManager.Instance;

    public ObservableCollection<DishCostDto> Dishes { get; } = [];

    [ObservableProperty]
    public partial string? Search { get; set; }

    /// <summary>Only dishes in a bad / very bad band (the alerts).</summary>
    [ObservableProperty]
    public partial bool AlertsOnly { get; set; }

    [ObservableProperty]
    public partial string? Summary { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated() => LoadCommand.Execute(null);

    /// <param name="tab">1 = open on the alerts.</param>
    public void Go(int tab) => AlertsOnly = tab == 1;

    partial void OnAlertsOnlyChanged(bool value) => LoadCommand.Execute(null);

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var q = string.IsNullOrWhiteSpace(Search) ? string.Empty : "&search=" + Uri.EscapeDataString(Search.Trim());
            var list = await api.GetAsync<List<DishCostDto>>($"{CostControlApi.Dishes}?alertsOnly={AlertsOnly.ToString().ToLowerInvariant()}{q}").ConfigureAwait(true) ?? [];
            Dishes.ReplaceAll(list);
            Summary = string.Format(T.Culture, T["Cost_Summary"], list.Count, list.Count(d => d.IsAlert));
            Message = null;
        }
        catch (HttpRequestException)
        {
            (Message, MessageIsError) = (T["Server_Unreachable"], true);
        }
    }
}

public partial class CostControlView
{
    public CostControlView() => InitializeComponent();
}
