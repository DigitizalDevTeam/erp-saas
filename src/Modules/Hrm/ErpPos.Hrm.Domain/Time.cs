using ErpPos.SharedKernel;

namespace ErpPos.Hrm.Domain;

/// <summary>How an employee's working hours are set (erp-saas work_schedule_type).</summary>
public enum WorkSchedule
{
    /// <summary>Company hours, or the employee's own start / end.</summary>
    Office = 0,

    /// <summary>A weekly roster: one shift per day of the week.</summary>
    Shift = 1,

    /// <summary>No fixed hours: never late, never early, no overtime.</summary>
    Flexible = 2,
}

/// <summary>Company working hours used when an employee has no hours of their own (one row).</summary>
public sealed class TimeSettings : Entity
{
    public TimeOnly CompanyStart { get; set; } = new(9, 0);

    public TimeOnly CompanyEnd { get; set; } = new(18, 0);
}

/// <summary>One day of an employee's weekly roster (erp-saas EmployeeWeeklyShift).</summary>
public sealed class WeeklyShift : Entity
{
    private WeeklyShift()
    {
    }

    public WeeklyShift(Guid employeeId, DayOfWeek day)
    {
        EmployeeId = employeeId;
        Day = day;
    }

    public Guid EmployeeId { get; private set; }

    public DayOfWeek Day { get; private set; }

    public string? Code { get; set; }

    public TimeOnly Start { get; set; }

    public TimeOnly End { get; set; }

    /// <summary>Ends the next day (night shift). Also true when <see cref="End"/> is not after <see cref="Start"/>.</summary>
    public bool CrossesMidnight { get; set; }
}

public enum AttendanceStatus
{
    Present = 0,
    Absent = 1,
    Leave = 2,
    Holiday = 3,

    /// <summary>Half day present.</summary>
    HalfDay = 4,
}

public enum AttendanceSource
{
    Manual = 0,
    Bulk = 1,
    Biometric = 2,
    ClockIn = 3,
}

/// <summary>An employee's day (erp-saas AttendanceEmployee): status, clock in / out, and the minutes late, left early, overtime.</summary>
public sealed class Attendance : Entity
{
    private Attendance()
    {
    }

    public Attendance(Guid employeeId, DateOnly date)
    {
        EmployeeId = employeeId;
        Date = date;
    }

    public Guid EmployeeId { get; private set; }

    public DateOnly Date { get; private set; }

    public AttendanceStatus Status { get; set; }

    public TimeOnly? ClockIn { get; set; }

    public TimeOnly? ClockOut { get; set; }

    public int LateMinutes { get; set; }

    public int EarlyMinutes { get; set; }

    public int OvertimeMinutes { get; set; }

    public AttendanceSource Source { get; set; }

    public string? Note { get; set; }
}

/// <summary>A kind of leave with the days allowed per year (erp-saas LeaveType).</summary>
public sealed class LeaveType : Entity
{
    private LeaveType()
    {
    }

    public LeaveType(string name, int daysPerYear)
    {
        Name = name;
        DaysPerYear = daysPerYear;
    }

    public string Name { get; set; } = string.Empty;

    public int DaysPerYear { get; set; }

    public bool IsPaid { get; set; } = true;

    public bool IsActive { get; set; } = true;
}

public enum LeaveStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
}

/// <summary>A leave request (erp-saas Leave): dates inclusive, approved or rejected by a manager.</summary>
public sealed class LeaveRequest : Entity
{
    private LeaveRequest()
    {
    }

    public LeaveRequest(Guid employeeId, Guid leaveTypeId, DateOnly appliedOn, DateOnly start, DateOnly end)
    {
        EmployeeId = employeeId;
        LeaveTypeId = leaveTypeId;
        AppliedOn = appliedOn;
        Start = start;
        End = end;
    }

    public Guid EmployeeId { get; private set; }

    public Guid LeaveTypeId { get; set; }

    public DateOnly AppliedOn { get; private set; }

    public DateOnly Start { get; set; }

    public DateOnly End { get; set; }

    /// <summary>Calendar days, both ends included (as erp-saas).</summary>
    public int Days { get; set; }

    public string? Reason { get; set; }

    public string? Remark { get; set; }

    public LeaveStatus Status { get; set; }

    public Guid? DecidedBy { get; set; }

    public DateTime? DecidedAtUtc { get; set; }
}

/// <summary>A public or company holiday (erp-saas Holiday), one day or a range.</summary>
public sealed class Holiday : Entity
{
    private Holiday()
    {
    }

    public Holiday(DateOnly date, string occasion)
    {
        Date = date;
        Occasion = occasion;
    }

    public DateOnly Date { get; set; }

    public DateOnly? EndDate { get; set; }

    public string Occasion { get; set; } = string.Empty;
}

/// <summary>Expected hours on one day.</summary>
public sealed record WorkWindow(TimeOnly Start, TimeOnly End, int GraceMinutes, bool Flexible, bool CrossesMidnight);

/// <summary>Minutes late, left early and overtime — the same rules as erp-saas EmployeeAttendanceScheduleService.</summary>
public static class AttendanceCalculator
{
    public static WorkWindow Window(Employee e, IReadOnlyList<WeeklyShift> roster, TimeSettings company, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(company);
        var grace = Math.Clamp(e.GraceMinutes, 0, 24 * 60);
        switch (e.WorkSchedule)
        {
            case WorkSchedule.Flexible:
                return new WorkWindow(company.CompanyStart, company.CompanyEnd, grace, true, false);
            case WorkSchedule.Shift:
                var s = roster.FirstOrDefault(r => r.EmployeeId == e.Id && r.Day == date.DayOfWeek);
                return s is null
                    ? new WorkWindow(company.CompanyStart, company.CompanyEnd, grace, true, false) // no shift that day: flexible, as erp-saas
                    : new WorkWindow(s.Start, s.End, grace, false, s.CrossesMidnight || s.End <= s.Start);
            default:
                var (start, end) = e.WorkStart is { } ws && e.WorkEnd is { } we ? (ws, we) : (company.CompanyStart, company.CompanyEnd);
                return new WorkWindow(start, end, grace, false, end <= start);
        }
    }

    public static (int Late, int Early, int Overtime) Metrics(DateOnly date, TimeOnly clockIn, TimeOnly? clockOut, WorkWindow w)
    {
        ArgumentNullException.ThrowIfNull(w);
        if (w.Flexible)
        {
            return (0, 0, 0);
        }

        var day = date.ToDateTime(TimeOnly.MinValue);
        var expectedStart = day + w.Start.ToTimeSpan() + TimeSpan.FromMinutes(w.GraceMinutes);
        var late = Math.Max(0, (int)Math.Floor((day + clockIn.ToTimeSpan() - expectedStart).TotalMinutes));
        if (clockOut is not { } outTime)
        {
            return (late, 0, 0);
        }

        var end = day + w.End.ToTimeSpan();
        var outAt = day + outTime.ToTimeSpan();
        if (w.CrossesMidnight)
        {
            end = end.AddDays(1);
            if (outTime <= w.Start)
            {
                outAt = outAt.AddDays(1);
            }
        }

        var early = Math.Max(0, (int)Math.Floor((end - outAt).TotalMinutes));
        var overtime = Math.Max(0, (int)Math.Floor((outAt - end).TotalMinutes));
        return (late, early, overtime);
    }

    /// <summary>Calendar days of a leave, both ends included.</summary>
    public static int LeaveDays(DateOnly start, DateOnly end) => end < start ? 0 : end.DayNumber - start.DayNumber + 1;
}
