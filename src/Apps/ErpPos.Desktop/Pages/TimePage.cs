using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Hrm.Contracts;
using ErpPos.Identity.Contracts;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Time (erp-saas Attendance, Manage Leave, Holidays, weekly shifts): the day's attendance for everyone (bulk), own clock in / out,
/// leave requests with approval and balances, the monthly report, biometric import, schedules, holidays and leave types.
/// </summary>
public sealed partial class TimeViewModel(IdentityApi api) : ObservableObject, IPageActivated, INavTarget
{
    private static LocalizationManager T => LocalizationManager.Instance;

    public ObservableCollection<DayRow> Day { get; } = [];

    public ObservableCollection<EmployeeLookup> Employees { get; } = [];

    public ObservableCollection<LeaveRow> Leaves { get; } = [];

    public ObservableCollection<LeaveTypeDto> LeaveTypes { get; } = [];

    public ObservableCollection<LeaveBalanceRow> Balances { get; } = [];

    public ObservableCollection<AttendanceReportRow> Report { get; } = [];

    public ObservableCollection<HolidayDto> Holidays { get; } = [];

    public ObservableCollection<RosterRow> Roster { get; } = [];

    public IReadOnlyList<OptionItem> Statuses { get; } =
        [new(null, "AttStatus_0", 0), new(null, "AttStatus_1", 1), new(null, "AttStatus_2", 2), new(null, "AttStatus_3", 3), new(null, "AttStatus_4", 4)];

    public IReadOnlyList<OptionItem> LeaveFilters { get; } =
        [new(null, "Leave_All", -1), new(null, "LeaveStatus_0", 0), new(null, "LeaveStatus_1", 1), new(null, "LeaveStatus_2", 2)];

    public IReadOnlyList<OptionItem> Schedules { get; } = [new(null, "WorkSched_0", 0), new(null, "WorkSched_1", 1), new(null, "WorkSched_2", 2)];

    public bool CanManage => api.PermissionLevel(TimePermissions.Manage) != PermissionMode.None;

    public bool CanApprove => api.PermissionLevel(TimePermissions.ApproveLeave) != PermissionMode.None;

    [ObservableProperty]
    public partial int TabIndex { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated()
    {
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(CanApprove));
        LeaveFilter ??= LeaveFilters[1];
        LoadCommand.Execute(null);
    }

    public void Go(int tab) => TabIndex = tab;

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            if (Employees.Count == 0)
            {
                Employees.ReplaceAll(await api.GetAsync<List<EmployeeLookup>>(HrmApi.Lookup).ConfigureAwait(true) ?? []);
            }

            LeaveTypes.ReplaceAll(await api.GetAsync<List<LeaveTypeDto>>(TimeApi.LeaveTypes).ConfigureAwait(true) ?? []);
            var s = await api.GetAsync<TimeSettingsDto>(TimeApi.Settings).ConfigureAwait(true);
            if (s is not null)
            {
                (CompanyStart, CompanyEnd) = (s.CompanyStart.ToString("HH:mm", CultureInfo.InvariantCulture), s.CompanyEnd.ToString("HH:mm", CultureInfo.InvariantCulture));
            }

            await LoadDayAsync().ConfigureAwait(true);
            await LoadLeavesAsync().ConfigureAwait(true);
            await LoadHolidaysAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    private static string? Hm(TimeOnly? t) => t?.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static bool TryTime(string? text, out TimeOnly? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var t = text.Trim().Replace('.', ':').Replace('h', ':');
        if (t.Length is 3 or 4 && t.All(char.IsDigit))
        {
            t = t.PadLeft(4, '0').Insert(2, ":");
        }

        if (TimeOnly.TryParseExact(t, ["H:mm", "HH:mm", "H:mm:ss", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var v))
        {
            value = v;
            return true;
        }

        return false;
    }

    private static string Minutes(int m) => m == 0 ? "" : $"{m / 60}:{m % 60:00}";

    // ---- day attendance ---------------------------------------------------------------------

    [ObservableProperty]
    public partial DateTime AttDate { get; set; } = DateTime.Today;

    partial void OnAttDateChanged(DateTime value) => _ = LoadDayAsync();

    private async Task LoadDayAsync()
    {
        try
        {
            var rows = await api.GetAsync<List<AttendanceDto>>($"{TimeApi.Attendance}?date={DateOnly.FromDateTime(AttDate):yyyy-MM-dd}").ConfigureAwait(true) ?? [];
            Day.ReplaceAll(rows.Select(r => new DayRow
            {
                EmployeeId = r.EmployeeId, Code = r.Code, FullName = r.FullName, Hint = r.Hint,
                Status = r.Status >= 0 ? Statuses[r.Status] : null, ClockIn = Hm(r.ClockIn), ClockOut = Hm(r.ClockOut), Note = r.Note,
                Late = Minutes(r.LateMinutes), Early = Minutes(r.EarlyMinutes), Overtime = Minutes(r.OvertimeMinutes),
            }));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void MarkAllPresent()
    {
        foreach (var r in Day.Where(r => r.Status is null))
        {
            (r.Status, r.ClockIn) = (Statuses[0], string.IsNullOrWhiteSpace(r.ClockIn) ? CompanyStart : r.ClockIn);
        }
    }

    [RelayCommand]
    private async Task SaveDayAsync()
    {
        var entries = new List<AttendanceEntry>();
        foreach (var r in Day.Where(r => r.Status is not null))
        {
            if (!TryTime(r.ClockIn, out var i) || !TryTime(r.ClockOut, out var o))
            {
                Show(string.Format(T.Culture, T["Att_BadTime"], r.FullName), error: true);
                return;
            }

            entries.Add(new AttendanceEntry(r.EmployeeId, r.Status!.Value, i, o, r.Note));
        }

        if (entries.Count == 0)
        {
            return;
        }

        if (await SendAsync<HrmResult>(HttpMethod.Post, TimeApi.Attendance, new SaveAttendanceRequest(DateOnly.FromDateTime(AttDate), entries)).ConfigureAwait(true) is { Success: true })
        {
            await LoadDayAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private Task ClockInAsync() => ClockAsync(false);

    [RelayCommand]
    private Task ClockOutAsync() => ClockAsync(true);

    private async Task ClockAsync(bool o)
    {
        if (await SendAsync<HrmResult>(HttpMethod.Post, TimeApi.Clock, new ClockRequest(o)).ConfigureAwait(true) is { Success: true })
        {
            Show(T[o ? "Att_ClockedOut" : "Att_ClockedIn"], error: false);
            await LoadDayAsync().ConfigureAwait(true);
        }
    }

    // ---- leave ------------------------------------------------------------------------------

    [ObservableProperty]
    public partial OptionItem? LeaveFilter { get; set; }

    partial void OnLeaveFilterChanged(OptionItem? value) => _ = LoadLeavesAsync();

    [ObservableProperty]
    public partial LeaveRow? SelectedLeave { get; set; }

    [ObservableProperty]
    public partial EmployeeLookup? LeaveEmployee { get; set; }

    [ObservableProperty]
    public partial LeaveTypeDto? LeaveType { get; set; }

    [ObservableProperty]
    public partial DateTime LeaveStart { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial DateTime LeaveEnd { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? LeaveReason { get; set; }

    [ObservableProperty]
    public partial string? LeaveRemark { get; set; }

    private async Task LoadLeavesAsync()
    {
        try
        {
            var status = LeaveFilter?.Value is { } v and >= 0 ? $"?status={v}" : "";
            Leaves.ReplaceAll((await api.GetAsync<List<LeaveDto>>(TimeApi.Leaves + status).ConfigureAwait(true) ?? []).Select(l => new LeaveRow(l, LeaveStatusText(l.Status))));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    public static string LeaveStatusText(int s) => T["LeaveStatus_" + s.ToString(CultureInfo.InvariantCulture)];

    [RelayCommand]
    private async Task RequestLeaveAsync()
    {
        if (LeaveEmployee is null || LeaveType is null)
        {
            Show(T["Leave_ChooseEmployeeType"], error: true);
            return;
        }

        if (await SendAsync<HrmResult>(HttpMethod.Post, TimeApi.Leaves,
                new SaveLeaveRequest(LeaveEmployee.Id, LeaveType.Id, DateOnly.FromDateTime(LeaveStart), DateOnly.FromDateTime(LeaveEnd), LeaveReason)).ConfigureAwait(true) is { Success: true })
        {
            LeaveReason = null;
            await LoadLeavesAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private Task ApproveLeaveAsync() => DecideAsync(true);

    [RelayCommand]
    private Task RejectLeaveAsync() => DecideAsync(false);

    private async Task DecideAsync(bool approve)
    {
        if (SelectedLeave?.Leave is { } l && await SendAsync<HrmResult>(HttpMethod.Post, TimeApi.Decide(l.Id), new DecideLeaveRequest(approve, LeaveRemark)).ConfigureAwait(true) is { Success: true })
        {
            LeaveRemark = null;
            await LoadLeavesAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task DeleteLeaveAsync()
    {
        if (SelectedLeave?.Leave is { } l && await SendAsync<HrmResult>(HttpMethod.Delete, TimeApi.Leave(l.Id), null).ConfigureAwait(true) is { Success: true })
        {
            await LoadLeavesAsync().ConfigureAwait(true);
        }
    }

    // ---- balances & monthly report ----------------------------------------------------------

    [ObservableProperty]
    public partial double BalanceYear { get; set; } = DateTime.Today.Year;

    [RelayCommand]
    private async Task LoadBalancesAsync()
    {
        try
        {
            Balances.ReplaceAll((await api.GetAsync<List<LeaveBalanceRow>>($"{TimeApi.LeaveBalances}?year={(int)BalanceYear}").ConfigureAwait(true) ?? [])
                .Where(b => b.Allowed > 0 || b.Taken > 0 || b.Pending > 0));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task PrintBalancesAsync() =>
        await Printing.DocumentPreview.ShowAsync(api, $"{TimeApi.LeaveReportPrint}?year={(int)BalanceYear}", "Time_TabBalances", PrintSlots.Hr).ConfigureAwait(true);

    [ObservableProperty]
    public partial DateTime ReportMonth { get; set; } = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    [RelayCommand]
    private async Task LoadReportAsync()
    {
        try
        {
            Report.ReplaceAll(await api.GetAsync<List<AttendanceReportRow>>($"{TimeApi.MonthReport}?year={ReportMonth.Year}&month={ReportMonth.Month}").ConfigureAwait(true) ?? []);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task PrintReportAsync() =>
        await Printing.DocumentPreview.ShowAsync(api, $"{TimeApi.MonthReportPrint}?year={ReportMonth.Year}&month={ReportMonth.Month}", "Time_TabReport", PrintSlots.Hr)
            .ConfigureAwait(true);

    // ---- biometric import -------------------------------------------------------------------

    [ObservableProperty]
    public partial string? ImportFile { get; set; }

    [ObservableProperty]
    public partial string? ImportResult { get; set; }

    [RelayCommand]
    private async Task ImportAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "CSV / TXT|*.csv;*.txt;*.dat|*.*|*.*" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        ImportFile = dialog.FileName;
        var text = await File.ReadAllTextAsync(dialog.FileName).ConfigureAwait(true);
        var r = await SendAsync<BiometricImportResult>(HttpMethod.Post, TimeApi.BiometricImport, new BiometricImportRequest(text), quiet: true).ConfigureAwait(true);
        if (r is null)
        {
            return;
        }

        ImportResult = string.Format(T.Culture, T["Att_ImportDone"], r.Punches, r.Days)
            + (r.Unknown.Count > 0 ? "\n" + T["Att_ImportUnknown"] + " " + string.Join(", ", r.Unknown) : "")
            + (r.Errors.Count > 0 ? "\n" + string.Join("\n", r.Errors) : "");
        Show(T["Users_Saved"], error: false);
        await LoadDayAsync().ConfigureAwait(true);
    }

    // ---- schedules --------------------------------------------------------------------------

    [ObservableProperty]
    public partial EmployeeLookup? ScheduleEmployee { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShift), nameof(IsOffice))]
    public partial OptionItem? Schedule { get; set; }

    public bool IsShift => Schedule?.Value == 1;

    public bool IsOffice => Schedule?.Value == 0;

    [ObservableProperty]
    public partial string? WorkStart { get; set; }

    [ObservableProperty]
    public partial string? WorkEnd { get; set; }

    [ObservableProperty]
    public partial double Grace { get; set; }

    [ObservableProperty]
    public partial string? CompanyStart { get; set; } = "09:00";

    [ObservableProperty]
    public partial string? CompanyEnd { get; set; } = "18:00";

    partial void OnScheduleEmployeeChanged(EmployeeLookup? value) => _ = OpenScheduleAsync(value?.Id);

    private async Task OpenScheduleAsync(Guid? id)
    {
        if (id is null)
        {
            return;
        }

        try
        {
            var s = await api.GetAsync<ScheduleDto>(TimeApi.Schedule(id.Value)).ConfigureAwait(true);
            if (s is null)
            {
                return;
            }

            (Schedule, WorkStart, WorkEnd, Grace) = (Schedules[s.WorkSchedule], Hm(s.WorkStart), Hm(s.WorkEnd), s.GraceMinutes);
            var days = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
            Roster.ReplaceAll(days.Select(d =>
            {
                var x = s.Roster.FirstOrDefault(r => r.Day == (int)d);
                return new RosterRow
                {
                    Day = (int)d, DayName = T.Culture.DateTimeFormat.GetDayName(d), Works = x is not null, Code = x?.Code,
                    Start = Hm(x?.Start) ?? CompanyStart, End = Hm(x?.End) ?? CompanyEnd,
                };
            }));
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task SaveScheduleAsync()
    {
        if (ScheduleEmployee is not { } e)
        {
            Show(T["Pay_ChooseEmployee"], error: true);
            return;
        }

        if (!TryTime(WorkStart, out var ws) || !TryTime(WorkEnd, out var we))
        {
            Show(string.Format(T.Culture, T["Att_BadTime"], e.FullName), error: true);
            return;
        }

        var roster = new List<ShiftDayDto>();
        foreach (var r in Roster.Where(r => r.Works))
        {
            if (!TryTime(r.Start, out var s) || !TryTime(r.End, out var en) || s is null || en is null)
            {
                Show(string.Format(T.Culture, T["Att_BadTime"], r.DayName), error: true);
                return;
            }

            roster.Add(new ShiftDayDto(r.Day, r.Code, s.Value, en.Value, en <= s));
        }

        await SendAsync<HrmResult>(HttpMethod.Put, TimeApi.Schedule(e.Id), new ScheduleDto(Schedule?.Value ?? 0, ws, we, (int)Grace, roster)).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task SaveCompanyHoursAsync()
    {
        if (!TryTime(CompanyStart, out var s) || !TryTime(CompanyEnd, out var e) || s is null || e is null)
        {
            Show(string.Format(T.Culture, T["Att_BadTime"], T["Time_CompanyHours"]), error: true);
            return;
        }

        await SendAsync<HrmResult>(HttpMethod.Put, TimeApi.Settings, new TimeSettingsDto(s.Value, e.Value)).ConfigureAwait(true);
    }

    // ---- holidays & leave types -------------------------------------------------------------

    [ObservableProperty]
    public partial double HolidayYear { get; set; } = DateTime.Today.Year;

    [ObservableProperty]
    public partial HolidayDto? SelectedHoliday { get; set; }

    [ObservableProperty]
    public partial DateTime HolidayDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial DateTime? HolidayEnd { get; set; }

    [ObservableProperty]
    public partial string? HolidayName { get; set; }

    [ObservableProperty]
    public partial LeaveTypeDto? SelectedType { get; set; }

    [ObservableProperty]
    public partial string? TypeName { get; set; }

    [ObservableProperty]
    public partial double TypeDays { get; set; }

    [ObservableProperty]
    public partial bool TypePaid { get; set; } = true;

    [ObservableProperty]
    public partial bool TypeActive { get; set; } = true;

    partial void OnHolidayYearChanged(double value) => _ = LoadHolidaysAsync();

    partial void OnSelectedHolidayChanged(HolidayDto? value)
    {
        if (value is not null)
        {
            (HolidayDate, HolidayEnd, HolidayName) = (value.Date.ToDateTime(TimeOnly.MinValue), value.EndDate?.ToDateTime(TimeOnly.MinValue), value.Occasion);
        }
    }

    partial void OnSelectedTypeChanged(LeaveTypeDto? value)
    {
        if (value is not null)
        {
            (TypeName, TypeDays, TypePaid, TypeActive) = (value.Name, value.DaysPerYear, value.IsPaid, value.IsActive);
        }
    }

    private async Task LoadHolidaysAsync()
    {
        try
        {
            Holidays.ReplaceAll(await api.GetAsync<List<HolidayDto>>($"{TimeApi.Holidays}?year={(int)HolidayYear}").ConfigureAwait(true) ?? []);
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void NewHoliday() => (SelectedHoliday, HolidayDate, HolidayEnd, HolidayName) = (null, DateTime.Today, null, null);

    [RelayCommand]
    private async Task SaveHolidayAsync()
    {
        var body = new SaveHolidayRequest(DateOnly.FromDateTime(HolidayDate), HolidayEnd is { } e ? DateOnly.FromDateTime(e) : null, HolidayName ?? "");
        var route = SelectedHoliday is { } h ? $"{TimeApi.Holidays}/{h.Id}" : TimeApi.Holidays;
        if (await SendAsync<HrmResult>(SelectedHoliday is null ? HttpMethod.Post : HttpMethod.Put, route, body).ConfigureAwait(true) is { Success: true })
        {
            await LoadHolidaysAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task DeleteHolidayAsync()
    {
        if (SelectedHoliday is { } h && await SendAsync<HrmResult>(HttpMethod.Delete, $"{TimeApi.Holidays}/{h.Id}", null).ConfigureAwait(true) is { Success: true })
        {
            NewHoliday();
            await LoadHolidaysAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void NewType() => (SelectedType, TypeName, TypeDays, TypePaid, TypeActive) = (null, null, 0, true, true);

    [RelayCommand]
    private async Task SaveTypeAsync()
    {
        var body = new SaveLeaveTypeRequest(TypeName ?? "", (int)TypeDays, TypePaid, TypeActive);
        var route = SelectedType is { } t ? $"{TimeApi.LeaveTypes}/{t.Id}" : TimeApi.LeaveTypes;
        if (await SendAsync<HrmResult>(SelectedType is null ? HttpMethod.Post : HttpMethod.Put, route, body).ConfigureAwait(true) is { Success: true })
        {
            LeaveTypes.ReplaceAll(await api.GetAsync<List<LeaveTypeDto>>(TimeApi.LeaveTypes).ConfigureAwait(true) ?? []);
        }
    }

    private async Task<TResult?> SendAsync<TResult>(HttpMethod method, string route, object? body, bool quiet = false) where TResult : class
    {
        try
        {
            var r = await api.SendJsonAsync<TResult>(method, route, body ?? new { }).ConfigureAwait(true);
            if (r is HrmResult h)
            {
                Show(h.Success ? T["Users_Saved"] : h.ErrorMessage ?? T["Common_Error"], !h.Success);
                return h.Success ? r : null;
            }

            if (r is null)
            {
                Show(T["Common_Error"], error: true);
            }
            else if (!quiet)
            {
                Show(T["Users_Saved"], error: false);
            }

            return r;
        }
        catch (HttpRequestException)
        {
            Show(T["Server_Unreachable"], error: true);
            return null;
        }
    }

    private void Show(string text, bool error) => (Message, MessageIsError) = (text, error);
}

public sealed record LeaveRow(LeaveDto Leave, string Status);

public sealed partial class DayRow : ObservableObject
{
    public Guid EmployeeId { get; init; }

    public string Code { get; init; } = string.Empty;

    public string FullName { get; init; } = string.Empty;

    public string? Hint { get; init; }

    public string? Late { get; init; }

    public string? Early { get; init; }

    public string? Overtime { get; init; }

    [ObservableProperty]
    public partial OptionItem? Status { get; set; }

    [ObservableProperty]
    public partial string? ClockIn { get; set; }

    [ObservableProperty]
    public partial string? ClockOut { get; set; }

    [ObservableProperty]
    public partial string? Note { get; set; }
}

public sealed partial class RosterRow : ObservableObject
{
    public int Day { get; init; }

    public string DayName { get; init; } = string.Empty;

    [ObservableProperty]
    public partial bool Works { get; set; }

    [ObservableProperty]
    public partial string? Code { get; set; }

    [ObservableProperty]
    public partial string? Start { get; set; }

    [ObservableProperty]
    public partial string? End { get; set; }
}

public partial class TimeView
{
    public TimeView() => InitializeComponent();
}
