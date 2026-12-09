using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Identity.Contracts;
using ErpPos.Sales.Contracts;
using ErpPos.Settings.Contracts;
using ErpPos.Treasury.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Till shift on the POS screen (erp-saas <c>PosShiftController</c>): no selling until the shift is
/// open; cash in / drop / expense, X report, counted close (Z) and the branch end of day.
/// </summary>
public sealed partial class PosViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShiftLabel), nameof(HasShift))]
    public partial CashSessionDto? Shift { get; set; }

    public bool HasShift => Shift is not null;

    public string ShiftLabel => Shift is null ? LocalizationManager.Instance["Pos_NoShift"] : $"{LocalizationManager.Instance["Pos_Shift"]} {Shift.Number}";

    /// <summary>No open shift on this till: the open-shift panel covers the screen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoPanel))]
    public partial bool NeedsShift { get; set; }

    [ObservableProperty]
    public partial double OpeningFloat { get; set; }

    [ObservableProperty]
    public partial bool DayClosed { get; set; }

    [ObservableProperty]
    public partial string? ShiftInfo { get; set; }

    public bool CanCashMove => api.PermissionLevel(SalesPermissions.CashMovement) != PermissionMode.None;

    public bool CanCloseShift => api.PermissionLevel(SalesPermissions.ShiftClose) != PermissionMode.None;

    public bool CanCloseDay => api.PermissionLevel(SalesPermissions.DayClose) != PermissionMode.None;

    private async Task LoadShiftAsync()
    {
        var t = LocalizationManager.Instance;
        var state = await api.GetAsync<ShiftStateDto>(SalesApi.Shift).ConfigureAwait(true);
        Shift = state?.Shift;
        NeedsShift = state is not null && state.Shift is null;
        DayClosed = state?.DayClosed ?? false;
        OpeningFloat = (double)(state?.SuggestedFloat ?? 0);
        ShiftInfo = state?.Shift is { } s
            ? string.Format(t.Culture, t["Pos_ShiftOpenedBy"], s.OpenedAtUtc.ToLocalTime().ToString("HH:mm", t.Culture), state.OpenedBy ?? "—")
            : null;
        OnPropertyChanged(nameof(CanCashMove));
        OnPropertyChanged(nameof(CanCloseShift));
        OnPropertyChanged(nameof(CanCloseDay));
    }

    [RelayCommand]
    private async Task OpenShiftAsync()
    {
        try
        {
            var r = await api.SendJsonAsync<TreasuryResult>(HttpMethod.Post, SalesApi.ShiftOpen, new OpenShiftRequest((decimal)OpeningFloat)).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                Show(ErrorText(r?.ErrorCode, r?.ErrorMessage), error: true);
                return;
            }

            Message = null;
            await LoadShiftAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    // ---- shift panel (X report) -----------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoPanel))]
    public partial bool IsShowingShift { get; set; }

    public ObservableCollection<ShiftLine> ShiftLines { get; } = [];

    public ObservableCollection<ShiftLine> ShiftMoves { get; } = [];

    private ShiftReportDto? _report;

    [RelayCommand]
    private async Task ShowShiftAsync()
    {
        if (Shift is null)
        {
            NeedsShift = true;
            return;
        }

        if (await LoadReportAsync().ConfigureAwait(true))
        {
            IsShowingShift = true;
        }
    }

    private async Task<bool> LoadReportAsync()
    {
        try
        {
            _report = Shift is null ? null : await api.GetAsync<ShiftReportDto>(SalesApi.ShiftReport(Shift.Id)).ConfigureAwait(true);
            if (_report is null)
            {
                return false;
            }

            ShiftLines.ReplaceAll(ReportLines(_report));
            var t = LocalizationManager.Instance;
            ShiftMoves.ReplaceAll(_report.Cash.Movements.Where(m => m.Kind is 4 or 5 or 6).Select(m => new ShiftLine(
                $"{m.PostedAtUtc.ToLocalTime():HH:mm}  {t["Pos_CashMove_" + m.Kind]}  {m.Category} {m.Note}".TrimEnd(), Money(m.Direction == 0 ? m.Amount : -m.Amount))));
            return true;
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
            return false;
        }
    }

    private static List<ShiftLine> ReportLines(ShiftReportDto r)
    {
        var t = LocalizationManager.Instance;
        var lines = new List<ShiftLine>
        {
            new($"{t["Pos_SalesCount"]} ({r.SalesCount})", Money(r.SalesTotal), true),
            new($"   {t["Pos_CreditSales"]}", Money(r.CreditSales)),
            new($"{t["Pos_Returns"]} ({r.ReturnCount})", Money(-r.Returns)),
            new($"{t["Pos_Voids"]} ({r.VoidCount})", Money(r.VoidTotal)),
            new(t["Pos_Discounts"], Money(r.Discounts)),
            new(t["Pos_Tips"], Money(r.Tips)),
        };
        lines.AddRange(r.ByMethod.Select(m => new ShiftLine($"   {m.Method} ({m.Count})", Money(m.Amount))));
        lines.Add(new(t["Pos_OpeningFloat"], Money(r.Cash.OpeningFloat), true));
        lines.Add(new($"+ {t["Pos_CashSales"]}", Money(r.Cash.CashSales)));
        lines.Add(new($"− {t["Pos_CashRefunds"]}", Money(-r.Cash.CashRefunds)));
        lines.Add(new($"+ {t["Pos_CashIn"]}", Money(r.Cash.CashIn)));
        lines.Add(new($"− {t["Pos_CashDrop"]}", Money(-r.Cash.CashDrops)));
        lines.Add(new($"− {t["Pos_Expense"]}", Money(-r.Cash.Expenses)));
        lines.Add(new(t["Pos_Expected"], Money(r.Shift.Status == 1 ? r.Shift.ExpectedCash : r.Cash.Expected), true));
        return lines;
    }

    [RelayCommand]
    private void CloseShiftPanel() => IsShowingShift = false;

    [RelayCommand]
    private async Task PrintShiftAsync()
    {
        if (Shift is not null)
        {
            await PrintSlipAsync(SalesApi.ShiftPrint(Shift.Id), auto: false).ConfigureAwait(true);
        }
    }

    // ---- cash in / drop / expense ---------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoPanel))]
    public partial bool IsCashMove { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CashTitle), nameof(CashIsExpense), nameof(CashAccountLabel))]
    public partial int CashKind { get; set; }

    public string CashTitle => LocalizationManager.Instance["Pos_CashMove_" + CashKind];

    public bool CashIsExpense => CashKind == (int)CashMoveKind.Expense;

    public string CashAccountLabel => LocalizationManager.Instance[CashKind == (int)CashMoveKind.CashIn ? "Pos_FromAccount" : "Pos_ToAccount"];

    [ObservableProperty]
    public partial double CashAmount { get; set; }

    [ObservableProperty]
    public partial string? CashCategory { get; set; }

    [ObservableProperty]
    public partial string? CashNote { get; set; }

    [ObservableProperty]
    public partial MoneyAccountDto? CashAccount { get; set; }

    public ObservableCollection<MoneyAccountDto> CashAccounts { get; } = [];

    [RelayCommand]
    private async Task StartCashAsync(string? kind)
    {
        CashKind = int.TryParse(kind, out var k) ? k : (int)CashMoveKind.CashIn;
        (CashAmount, CashCategory, CashNote, CashAccount) = (0, null, null, null);
        try
        {
            var accounts = await api.GetAsync<List<MoneyAccountDto>>(TreasuryApi.Accounts).ConfigureAwait(true) ?? [];
            CashAccounts.ReplaceAll(accounts.Where(a => a.Kind != 3));
        }
        catch (HttpRequestException)
        {
            CashAccounts.Clear();
        }

        IsCashMove = true;
    }

    [RelayCommand]
    private void CancelCash() => IsCashMove = false;

    [RelayCommand]
    private async Task SaveCashAsync()
    {
        try
        {
            var r = await api.SendJsonAsync<TreasuryResult>(HttpMethod.Post, SalesApi.ShiftCash,
                new CashMoveRequest(CashKind, (decimal)CashAmount, CashIsExpense ? null : CashAccount?.Id, CashCategory, CashNote)).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                Show(ErrorText(r?.ErrorCode, r?.ErrorMessage), error: true);
                return;
            }

            IsCashMove = false;
            Show(string.Format(LocalizationManager.Instance.Culture, LocalizationManager.Instance["Pos_CashDone"], CashTitle, Money((decimal)CashAmount)), error: false);
            await LoadReportAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    // ---- close (Z) ------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoPanel))]
    public partial bool IsClosingShift { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CloseDifferenceText), nameof(CloseHasDifference))]
    public partial double CountedCash { get; set; }

    [ObservableProperty]
    public partial string? CloseNote { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CloseExpectedText), nameof(CloseDifferenceText), nameof(CloseHasDifference))]
    public partial decimal CloseExpected { get; set; }

    public string CloseExpectedText => Money(CloseExpected);

    public string CloseDifferenceText => Money((decimal)CountedCash - CloseExpected);

    public bool CloseHasDifference => (decimal)CountedCash != CloseExpected;

    [RelayCommand]
    private async Task StartCloseShiftAsync()
    {
        if (!await LoadReportAsync().ConfigureAwait(true) || _report is null)
        {
            return;
        }

        (CloseExpected, CountedCash, CloseNote) = (_report.Cash.Expected, 0, null);
        IsClosingShift = true;
    }

    [RelayCommand]
    private void CancelCloseShift() => IsClosingShift = false;

    [RelayCommand]
    private async Task ConfirmCloseShiftAsync()
    {
        if (Shift is not { } shift)
        {
            return;
        }

        try
        {
            var r = await api.SendJsonAsync<TreasuryResult>(HttpMethod.Post, SalesApi.ShiftClose(shift.Id),
                new CloseShiftRequest((decimal)CountedCash, CloseNote)).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                Show(ErrorText(r?.ErrorCode, r?.ErrorMessage), error: true);
                return;
            }

            (IsClosingShift, IsShowingShift) = (false, false);
            Show(string.Format(LocalizationManager.Instance.Culture, LocalizationManager.Instance["Pos_ShiftClosedDone"], shift.Number), error: false);
            await PrintSlipAsync(SalesApi.ShiftPrint(shift.Id), auto: true).ConfigureAwait(true);
            await LoadShiftAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    // ---- end of day -----------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoPanel))]
    public partial bool IsShowingDay { get; set; }

    [ObservableProperty]
    public partial string? DayTitle { get; set; }

    [ObservableProperty]
    public partial bool DayIsClosed { get; set; }

    public ObservableCollection<ShiftLine> DayLines { get; } = [];

    [RelayCommand]
    private async Task ShowDayAsync()
    {
        try
        {
            var d = await api.GetAsync<DaySummaryDto>(SalesApi.DayClose).ConfigureAwait(true);
            if (d is null)
            {
                return;
            }

            var t = LocalizationManager.Instance;
            DayTitle = $"{d.Branch} · {d.BusinessDate.ToString("d", t.Culture)} · {t[d.Closed ? "Pos_DayClosed" : "Pos_DayOpen"]}";
            DayIsClosed = d.Closed;
            var lines = new List<ShiftLine>
            {
                new($"{t["Pos_SalesCount"]} ({d.SalesCount})", Money(d.SalesTotal), true),
                new($"   {t["Pos_CreditSales"]}", Money(d.CreditSales)),
                new(t["Pos_Returns"], Money(-d.Returns)),
            };
            lines.AddRange(d.ByMethod.Select(m => new ShiftLine($"   {m.Method} ({m.Count})", Money(m.Amount))));
            lines.Add(new(t["Pos_Expected"], Money(d.Expected), true));
            lines.Add(new(t["Pos_Counted"], Money(d.Counted)));
            lines.Add(new(t["Pos_Difference"], Money(d.Difference), d.Difference != 0));
            lines.AddRange(d.Shifts.Select(s => new ShiftLine(
                $"{s.Shift.Number} · {s.Till} · {s.OpenedBy} · {t[s.Shift.Status == 1 ? "Pos_ShiftClosed" : "Pos_ShiftOpen"]}", Money(s.SalesTotal))));
            DayLines.ReplaceAll(lines);
            IsShowingDay = true;
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void CloseDayPanel() => IsShowingDay = false;

    [RelayCommand]
    private async Task CloseDayAsync()
    {
        try
        {
            var r = await api.SendJsonAsync<TreasuryResult>(HttpMethod.Post, SalesApi.DayClose, new DayCloseRequest(null, null, null)).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                Show(ErrorText(r?.ErrorCode, r?.ErrorMessage), error: true);
                return;
            }

            Show(LocalizationManager.Instance["Pos_DayClosedDone"], error: false);
            await PrintSlipAsync(SalesApi.DayPrint, auto: true).ConfigureAwait(true);
            await ShowDayAsync().ConfigureAwait(true);
            await LoadShiftAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private Task PrintDayAsync() => PrintSlipAsync(SalesApi.DayPrint, auto: false);

    /// <summary>X / Z / end-of-day slips go to this PC's till-slip printer (straight away when set so, else preview).</summary>
    private async Task PrintSlipAsync(string route, bool auto)
    {
        try
        {
            var doc = await api.GetAsync<RenderedDocumentDto>(route).ConfigureAwait(true);
            if (doc is null)
            {
                return;
            }

            var title = LocalizationManager.Instance["Pos_ShiftSlip"];
            if (auto && await printer.AutoPrintAsync(doc, PrintSlots.TillSlips, title).ConfigureAwait(true))
            {
                return;
            }

            await printer.PrintAsync(doc, PrintSlots.TillSlips, title).ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    /// <summary>A server error code in the user's language ("PosErr_shift_reason"), or the server's text.</summary>
    private static string ErrorText(string? code, string? message)
    {
        var t = LocalizationManager.Instance;
        var key = t["PosErr_" + (code ?? "failed").Replace('.', '_')];
        return key.StartsWith('[') ? message ?? t["Common_Error"] : key;
    }
}

/// <summary>A label / amount row of a shift or day summary.</summary>
public sealed record ShiftLine(string Label, string Value, bool Strong = false);
