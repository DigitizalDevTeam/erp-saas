using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Sales.Contracts;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Back-office POS shifts (erp-saas "POS Shifts") and the day summary / end-of-day report ("Day Summary", "EOD Report"):
/// the shifts of a day with their X / Z slip, and the branch day totals with the end-of-day slip.
/// </summary>
public sealed partial class PosShiftsViewModel(IdentityApi api) : ObservableObject, IPageActivated, INavTarget
{
    private static LocalizationManager T => LocalizationManager.Instance;

    public ObservableCollection<ShiftRow> Shifts { get; } = [];

    public ObservableCollection<MethodRow> DayMethods { get; } = [];

    [ObservableProperty]
    public partial DateTime Date { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial int TabIndex { get; set; }

    [ObservableProperty]
    public partial string? DayTitle { get; set; }

    [ObservableProperty]
    public partial string? DayStatus { get; set; }

    [ObservableProperty]
    public partial string? DaySales { get; set; }

    [ObservableProperty]
    public partial string? DayCredit { get; set; }

    [ObservableProperty]
    public partial string? DayReturns { get; set; }

    [ObservableProperty]
    public partial string? DayExpected { get; set; }

    [ObservableProperty]
    public partial string? DayCounted { get; set; }

    [ObservableProperty]
    public partial string? DayDifference { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated() => LoadCommand.Execute(null);

    /// <param name="tab">0 shifts, 1 day summary / end of day.</param>
    public void Go(int tab) => TabIndex = tab;

    partial void OnDateChanged(DateTime value) => LoadCommand.Execute(null);

    [RelayCommand]
    private async Task LoadAsync()
    {
        var day = $"?date={Date:yyyy-MM-dd}";
        try
        {
            var shifts = await api.GetAsync<List<ShiftReportDto>>(SalesApi.Shifts + day).ConfigureAwait(true) ?? [];
            Shifts.ReplaceAll(shifts.Select(s => new ShiftRow(s.Shift.Id, s.Shift.Number, s.Till, s.OpenedBy ?? string.Empty, s.ClosedBy ?? string.Empty,
                s.Shift.OpenedAtUtc.ToLocalTime().ToString("t", T.Culture), s.Shift.ClosedAtUtc?.ToLocalTime().ToString("t", T.Culture) ?? string.Empty,
                T[s.Shift.Status == 0 ? "Shifts_Open" : "Shifts_Closed"], s.SalesCount, PosViewModel.Money(s.SalesTotal), PosViewModel.Money(s.Cash.Expected),
                s.Shift.Status == 0 ? string.Empty : PosViewModel.Money(s.Shift.CountedCash), s.Shift.Status == 0 ? string.Empty : PosViewModel.Money(s.Shift.Difference))));

            var d = await api.GetAsync<DaySummaryDto>(SalesApi.DayClose + day).ConfigureAwait(true);
            DayMethods.Clear();
            if (d is null)
            {
                (DayTitle, DayStatus, DaySales, DayCredit, DayReturns, DayExpected, DayCounted, DayDifference) =
                    (null, T["Shifts_NoDay"], null, null, null, null, null, null);
                return;
            }

            DayTitle = $"{d.Branch} · {d.BusinessDate.ToString("D", T.Culture)}";
            DayStatus = T[d.Closed ? "Shifts_DayClosed" : "Shifts_DayOpen"];
            DaySales = $"{PosViewModel.Money(d.SalesTotal)} ({d.SalesCount})";
            (DayCredit, DayReturns) = (PosViewModel.Money(d.CreditSales), PosViewModel.Money(d.Returns));
            (DayExpected, DayCounted, DayDifference) = (PosViewModel.Money(d.Expected), PosViewModel.Money(d.Counted), PosViewModel.Money(d.Difference));
            foreach (var m in d.ByMethod)
            {
                DayMethods.Add(new MethodRow(m.Method, m.Count, PosViewModel.Money(m.Amount)));
            }

            Message = null;
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    /// <summary>X (open) or Z (closed) slip of a shift.</summary>
    [RelayCommand]
    private async Task PrintShiftAsync(ShiftRow? row)
    {
        if (row is not null && await Printing.DocumentPreview.ShowAsync(api, SalesApi.ShiftPrint(row.Id), "Pos_ShiftSlip", PrintSlots.TillSlips)
                .ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    /// <summary>End-of-day slip of the branch.</summary>
    [RelayCommand]
    private async Task PrintDayAsync()
    {
        if (await Printing.DocumentPreview.ShowAsync(api, $"{SalesApi.DayPrint}?date={Date:yyyy-MM-dd}", "Shifts_Eod", PrintSlots.TillSlips)
                .ConfigureAwait(true) is { } error)
        {
            Show(error, error: true);
        }
    }

    private void Show(string text, bool error) => (Message, MessageIsError) = (text, error);
}

public sealed record ShiftRow(Guid Id, string Number, string Till, string OpenedBy, string ClosedBy, string Opened, string Closed, string Status,
    int Sales, string Total, string Expected, string Counted, string Difference);

public sealed record MethodRow(string Method, int Count, string Amount);

public partial class PosShiftsView
{
    public PosShiftsView() => InitializeComponent();
}
