namespace ErpPos.Hrm.Contracts;

public static class TimeApi
{
    /// <summary>GET / PUT <see cref="TimeSettingsDto"/>.</summary>
    public const string Settings = "/api/v1/hrm/time/settings";

    /// <summary>GET <see cref="ScheduleDto"/> ; PUT <see cref="ScheduleDto"/>: an employee's hours and weekly roster.</summary>
    public static string Schedule(Guid employeeId) => $"/api/v1/hrm/time/schedule/{employeeId}";

    /// <summary>GET ?date= : every active employee's day (with or without a record) ; POST <see cref="SaveAttendanceRequest"/> (one or many).</summary>
    public const string Attendance = "/api/v1/hrm/time/attendance";

    /// <summary>POST <see cref="ClockRequest"/>: the signed-in user's own clock in / out.</summary>
    public const string Clock = "/api/v1/hrm/time/clock";

    /// <summary>POST <see cref="BiometricImportRequest"/>: punches from a device export (CSV).</summary>
    public const string BiometricImport = "/api/v1/hrm/time/attendance/import";

    /// <summary>GET ?year=&amp;month= : <see cref="AttendanceReportRow"/> per employee.</summary>
    public const string MonthReport = "/api/v1/hrm/time/attendance/report";

    /// <summary>GET the month report as a printable document.</summary>
    public const string MonthReportPrint = "/api/v1/hrm/time/attendance/report/print";

    /// <summary>GET ; POST <see cref="SaveLeaveTypeRequest"/>; PUT LeaveTypes + "/{id}".</summary>
    public const string LeaveTypes = "/api/v1/hrm/time/leave-types";

    /// <summary>GET ?status=&amp;employeeId=&amp;year= ; POST <see cref="SaveLeaveRequest"/>.</summary>
    public const string Leaves = "/api/v1/hrm/time/leaves";

    /// <summary>PUT (pending only) / DELETE one request.</summary>
    public static string Leave(Guid id) => $"{Leaves}/{id}";

    /// <summary>POST <see cref="DecideLeaveRequest"/>: approve or reject.</summary>
    public static string Decide(Guid id) => $"{Leaves}/{id}/decide";

    /// <summary>GET ?year= : leave days allowed, taken and left per employee and type.</summary>
    public const string LeaveBalances = "/api/v1/hrm/time/leave-balances";

    /// <summary>GET the leave report as a printable document (?year=).</summary>
    public const string LeaveReportPrint = "/api/v1/hrm/time/leave-balances/print";

    /// <summary>GET ?year= ; POST <see cref="SaveHolidayRequest"/>; PUT / DELETE Holidays + "/{id}".</summary>
    public const string Holidays = "/api/v1/hrm/time/holidays";
}

public static class TimePermissions
{
    public const string View = "hrm.time.view";

    /// <summary>Attendance, schedules, holidays, leave types; entering leave for others.</summary>
    public const string Manage = "hrm.time.manage";

    public const string ApproveLeave = "hrm.leave.approve";
}

public sealed record TimeSettingsDto(TimeOnly CompanyStart, TimeOnly CompanyEnd);

public sealed record ShiftDayDto(int Day, string? Code, TimeOnly Start, TimeOnly End, bool CrossesMidnight);

/// <param name="WorkSchedule">0 office, 1 shift, 2 flexible.</param>
public sealed record ScheduleDto(int WorkSchedule, TimeOnly? WorkStart, TimeOnly? WorkEnd, int GraceMinutes, IReadOnlyList<ShiftDayDto> Roster);

/// <param name="Status">0 present, 1 absent, 2 leave, 3 holiday, 4 half day; -1 nothing recorded.</param>
public sealed record AttendanceDto(Guid? Id, Guid EmployeeId, string Code, string FullName, DateOnly Date, int Status, TimeOnly? ClockIn, TimeOnly? ClockOut,
    int LateMinutes, int EarlyMinutes, int OvertimeMinutes, int Source, string? Note, string? Hint);

public sealed record AttendanceEntry(Guid EmployeeId, int Status, TimeOnly? ClockIn, TimeOnly? ClockOut, string? Note);

/// <summary>One day for one or many employees (manual or bulk).</summary>
public sealed record SaveAttendanceRequest(DateOnly Date, IReadOnlyList<AttendanceEntry> Entries);

/// <param name="Out">false = clock in, true = clock out.</param>
public sealed record ClockRequest(bool Out);

/// <summary>CSV text: one punch per line, "biometric id, yyyy-MM-dd HH:mm[:ss]" (other columns ignored). First punch of a day is in, last is out.</summary>
public sealed record BiometricImportRequest(string Csv);

public sealed record BiometricImportResult(int Punches, int Days, IReadOnlyList<string> Unknown, IReadOnlyList<string> Errors);

public sealed record AttendanceReportRow(Guid EmployeeId, string Code, string FullName, int Present, int HalfDays, int Absent, int Leave, int Holidays,
    int LateMinutes, int EarlyMinutes, int OvertimeMinutes);

public sealed record LeaveTypeDto(Guid Id, string Name, int DaysPerYear, bool IsPaid, bool IsActive);

public sealed record SaveLeaveTypeRequest(string Name, int DaysPerYear, bool IsPaid, bool IsActive);

/// <param name="Status">0 pending, 1 approved, 2 rejected.</param>
public sealed record LeaveDto(Guid Id, Guid EmployeeId, string Code, string FullName, Guid LeaveTypeId, string LeaveType, DateOnly AppliedOn, DateOnly Start, DateOnly End,
    int Days, string? Reason, string? Remark, int Status, DateTime? DecidedAtUtc);

public sealed record SaveLeaveRequest(Guid EmployeeId, Guid LeaveTypeId, DateOnly Start, DateOnly End, string? Reason);

public sealed record DecideLeaveRequest(bool Approve, string? Remark);

public sealed record LeaveBalanceRow(Guid EmployeeId, string Code, string FullName, Guid LeaveTypeId, string LeaveType, int Allowed, int Taken, int Pending, int Left);

public sealed record HolidayDto(Guid Id, DateOnly Date, DateOnly? EndDate, string Occasion);

public sealed record SaveHolidayRequest(DateOnly Date, DateOnly? EndDate, string Occasion);
