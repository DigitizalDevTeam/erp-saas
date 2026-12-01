using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Sales.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>Restaurant reports (erp-saas "Restaurant Reports"): one report at a time over a date range.</summary>
public sealed partial class RestaurantReportsViewModel(IdentityApi api) : ObservableObject, IPageActivated, INavTarget
{
    private static LocalizationManager T => LocalizationManager.Instance;

    /// <summary>The reports, in the erp-saas order (Value = index in <see cref="RestaurantReports.All"/>).</summary>
    public IReadOnlyList<OptionItem> Reports { get; } =
        RestaurantReports.All.Select((k, i) => new OptionItem(null, "RRep_" + k, i)).ToList();

    public ObservableCollection<RestaurantReportRowDto> Rows { get; } = [];

    [ObservableProperty]
    public partial OptionItem? Report { get; set; }

    [ObservableProperty]
    public partial DateTime From { get; set; } = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    [ObservableProperty]
    public partial DateTime To { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? Hint { get; set; }

    [ObservableProperty]
    public partial string? TotalsText { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated()
    {
        Report ??= Reports[0];
        LoadCommand.Execute(null);
    }

    /// <param name="tab">Index of the report to open.</param>
    public void Go(int tab) => Report = Reports.ElementAtOrDefault(tab) ?? Reports[0];

    partial void OnReportChanged(OptionItem? value) => LoadCommand.Execute(null);

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (Report is null)
        {
            return;
        }

        var kind = RestaurantReports.All[Report.Value];
        Hint = T["RRepHint_" + kind];
        try
        {
            var rows = await api.GetAsync<List<RestaurantReportRowDto>>($"{RestaurantReportApi.Report(kind)}?from={From:yyyy-MM-dd}&to={To:yyyy-MM-dd}")
                .ConfigureAwait(true) ?? [];
            Rows.ReplaceAll(rows);
            TotalsText = string.Format(T.Culture, T["RRep_Totals"], rows.Count, PosViewModel.Money(rows.Sum(r => r.Amount)),
                PosViewModel.Money(rows.Sum(r => r.Cost)), PosViewModel.Money(rows.Sum(r => r.Profit)));
            Message = null;
        }
        catch (HttpRequestException)
        {
            (Message, MessageIsError) = (T["Server_Unreachable"], true);
        }
    }
}

public partial class RestaurantReportsView
{
    public RestaurantReportsView() => InitializeComponent();
}
