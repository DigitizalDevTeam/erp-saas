using System.Globalization;
using ErpPos.Hrm.Contracts;
using ErpPos.Hrm.Domain;
using ErpPos.Platform.Data;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Hrm.Infrastructure;

/// <summary>
/// Time (erp-saas Attendance, Leave, Holidays, weekly shifts): attendance with late / early / overtime worked out
/// like erp-saas, clock in / out, biometric import, leave types and requests with approval, holidays and the monthly report.
/// </summary>
public sealed class TimeService(ErpPosDbContext db, IClock clock, ICurrentActor actor)
{
    private static DateOnly LocalToday => DateOnly.FromDateTime(DateTime.Now);

    // ---- settings & schedules ---------------------------------------------------------------

    public async Task<TimeSettings> SettingsAsync(CancellationToken ct = default) =>
        await db.Set<TimeSettings>().AsNoTracking().FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? new TimeSettings();

    public async Task<TimeSettingsDto> GetSettingsAsync(CancellationToken ct = default)
    {
        var s = await SettingsAsync(ct).ConfigureAwait(false);
        return new TimeSettingsDto(s.CompanyStart, s.CompanyEnd);
    }

    public async Task<HrmResult> SaveSettingsAsync(TimeSettingsDto r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var s = await db.Set<TimeSettings>().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (s is null)
        {
            s = new TimeSettings();
            db.Add(s);
        }

        (s.CompanyStart, s.CompanyEnd) = (r.CompanyStart, r.CompanyEnd);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(s.Id);
    }

    public async Task<ScheduleDto?> GetScheduleAsync(Guid employeeId, CancellationToken ct = default)
    {
        var e = await db.Set<Employee>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == employeeId && !x.IsDeleted, ct).ConfigureAwait(false);
        if (e is null)
        {
            return null;
        }

        var roster = await db.Set<WeeklyShift>().AsNoTracking().Where(s => s.EmployeeId == employeeId).OrderBy(s => s.Day).ToListAsync(ct).ConfigureAwait(false);
        return new ScheduleDto((int)e.WorkSchedule, e.WorkStart, e.WorkEnd, e.GraceMinutes,
            roster.Select(s => new ShiftDayDto((int)s.Day, s.Code, s.Start, s.End, s.CrossesMidnight)).ToList());
    }

    public async Task<HrmResult> SaveScheduleAsync(Guid employeeId, ScheduleDto r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var e = await db.Set<Employee>().FirstOrDefaultAsync(x => x.Id == employeeId && !x.IsDeleted, ct).ConfigureAwait(false);
        if (e is null)
        {
            return HrmResult.Fail("employee.not_found", "Employee not found.");
        }

        if (!Enum.IsDefined(typeof(WorkSchedule), r.WorkSchedule) || r.GraceMinutes is < 0 or > 1440 || (r.WorkStart is null) != (r.WorkEnd is null)
            || r.Roster.Any(d => d.Day is < 0 or > 6) || r.Roster.GroupBy(d => d.Day).Any(g => g.Count() > 1))
        {
            return HrmResult.Fail("time.schedule_invalid", "Check the hours: give both start and end, and one shift per day at most.");
        }

        (e.WorkSchedule, e.WorkStart, e.WorkEnd, e.GraceMinutes) = ((WorkSchedule)r.WorkSchedule, r.WorkStart, r.WorkEnd, r.GraceMinutes);
        var old = await db.Set<WeeklyShift>().Where(s => s.EmployeeId == employeeId).ToListAsync(ct).ConfigureAwait(false);
        db.RemoveRange(old.Where(o => r.Roster.All(d => d.Day != (int)o.Day)));
        foreach (var d in r.Roster)
        {
            var row = old.FirstOrDefault(o => (int)o.Day == d.Day);
            if (row is null)
            {
                row = new WeeklyShift(employeeId, (DayOfWeek)d.Day);
                db.Add(row);
            }

            (row.Code, row.Start, row.End, row.CrossesMidnight) = (Clean(d.Code, 20), d.Start, d.End, d.CrossesMidnight || d.End <= d.Start);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(e.Id);
    }

    // ---- attendance -------------------------------------------------------------------------

    private IQueryable<Employee> OnStaff(DateOnly from, DateOnly to) =>
        db.Set<Employee>().AsNoTracking().Where(e => !e.IsDeleted && e.HireDate <= to && (e.LeaveDate == null || e.LeaveDate >= from));

    /// <summary>Every employee on the staff that day, with their record or what the day is (holiday, approved leave).</summary>
    public async Task<IReadOnlyList<AttendanceDto>> DayAsync(DateOnly date, Guid? branchId, CancellationToken ct = default)
    {
        var employees = await OnStaff(date, date).Where(e => branchId == null || e.BranchId == branchId).OrderBy(e => e.FullName).ToListAsync(ct).ConfigureAwait(false);
        var ids = employees.Select(e => e.Id).ToList();
        var records = await db.Set<Attendance>().AsNoTracking().Where(a => a.Date == date && ids.Contains(a.EmployeeId)).ToDictionaryAsync(a => a.EmployeeId, ct).ConfigureAwait(false);
        var holiday = await HolidayOnAsync(date, ct).ConfigureAwait(false);
        var leaves = await ApprovedLeavesAsync(date, date, ct).ConfigureAwait(false);
        var types = await db.Set<LeaveType>().AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct).ConfigureAwait(false);
        return employees.Select(e =>
        {
            var leave = leaves.FirstOrDefault(l => l.EmployeeId == e.Id);
            var hint = holiday is not null ? holiday.Occasion : leave is not null ? types.GetValueOrDefault(leave.LeaveTypeId) : null;
            return records.TryGetValue(e.Id, out var a)
                ? new AttendanceDto(a.Id, e.Id, e.Code, e.FullName, date, (int)a.Status, a.ClockIn, a.ClockOut, a.LateMinutes, a.EarlyMinutes, a.OvertimeMinutes, (int)a.Source, a.Note, hint)
                : new AttendanceDto(null, e.Id, e.Code, e.FullName, date, -1, null, null, 0, 0, 0, 0, null, hint);
        }).ToList();
    }

    private async Task<Holiday?> HolidayOnAsync(DateOnly date, CancellationToken ct) =>
        await db.Set<Holiday>().AsNoTracking().Where(h => h.Date <= date && (h.EndDate ?? h.Date) >= date).FirstOrDefaultAsync(ct).ConfigureAwait(false);

    private async Task<List<LeaveRequest>> ApprovedLeavesAsync(DateOnly from, DateOnly to, CancellationToken ct) =>
        await db.Set<LeaveRequest>().AsNoTracking().Where(l => l.Status == LeaveStatus.Approved && l.Start <= to && l.End >= from).ToListAsync(ct).ConfigureAwait(false);

    public async Task<HrmResult> SaveAttendanceAsync(SaveAttendanceRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Date > LocalToday)
        {
            return HrmResult.Fail("time.future", "Attendance cannot be entered for a day that has not come yet.");
        }

        foreach (var x in r.Entries.Where(x => x.Status >= 0))
        {
            if (!Enum.IsDefined(typeof(AttendanceStatus), x.Status))
            {
                return HrmResult.Fail("time.status_invalid", "Unknown attendance status.");
            }

            if (x.Status is (int)AttendanceStatus.Present or (int)AttendanceStatus.HalfDay && x.ClockIn is null)
            {
                return HrmResult.Fail("time.clock_in_required", "Give the clock-in time of everyone present.");
            }

            if (x.ClockIn is null && x.ClockOut is not null)
            {
                return HrmResult.Fail("time.clock_out_without_in", "A clock-out needs a clock-in.");
            }
        }

        var source = r.Entries.Count > 1 ? AttendanceSource.Bulk : AttendanceSource.Manual;
        await ApplyAsync(r.Date, r.Entries.Where(x => x.Status >= 0).Select(x => ((AttendanceStatus)x.Status, x.EmployeeId, x.ClockIn, x.ClockOut, x.Note)).ToList(), source, ct)
            .ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok();
    }

    private async Task ApplyAsync(DateOnly date, List<(AttendanceStatus Status, Guid EmployeeId, TimeOnly? In, TimeOnly? Out, string? Note)> entries, AttendanceSource source,
        CancellationToken ct)
    {
        var ids = entries.Select(e => e.EmployeeId).ToList();
        var employees = await db.Set<Employee>().AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct).ConfigureAwait(false);
        var roster = await db.Set<WeeklyShift>().AsNoTracking().Where(s => ids.Contains(s.EmployeeId)).ToListAsync(ct).ConfigureAwait(false);
        var settings = await SettingsAsync(ct).ConfigureAwait(false);
        var existing = await db.Set<Attendance>().Where(a => a.Date == date && ids.Contains(a.EmployeeId)).ToDictionaryAsync(a => a.EmployeeId, ct).ConfigureAwait(false);
        foreach (var (status, employeeId, clockIn, clockOut, note) in entries)
        {
            if (!employees.TryGetValue(employeeId, out var e))
            {
                continue;
            }

            if (!existing.TryGetValue(employeeId, out var a))
            {
                a = new Attendance(employeeId, date);
                db.Add(a);
                existing[employeeId] = a;
            }

            var worked = status is AttendanceStatus.Present or AttendanceStatus.HalfDay;
            (a.Status, a.ClockIn, a.ClockOut, a.Source, a.Note) = (status, worked ? clockIn : null, worked ? clockOut : null, source, Clean(note, 300));
            (a.LateMinutes, a.EarlyMinutes, a.OvertimeMinutes) = worked && a.ClockIn is { } i
                ? AttendanceCalculator.Metrics(date, i, a.ClockOut, AttendanceCalculator.Window(e, roster, settings, date))
                : (0, 0, 0);
        }
    }

    /// <summary>The signed-in user clocks in or out now (erp-saas dashboard clock in / out).</summary>
    public async Task<HrmResult> ClockAsync(ClockRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var e = actor.UserId is { } user
            ? await db.Set<Employee>().AsNoTracking().FirstOrDefaultAsync(x => x.UserId == user && !x.IsDeleted && x.IsActive, ct).ConfigureAwait(false)
            : null;
        if (e is null)
        {
            return HrmResult.Fail("time.not_employee", "Your login is not linked to an employee.");
        }

        var now = DateTime.Now;
        var today = DateOnly.FromDateTime(now);
        var time = new TimeOnly(now.Hour, now.Minute);
        var a = await db.Set<Attendance>().AsNoTracking().FirstOrDefaultAsync(x => x.EmployeeId == e.Id && x.Date == today, ct).ConfigureAwait(false);
        if (!r.Out && a?.ClockIn is not null)
        {
            return HrmResult.Fail("time.already_in", "You have already clocked in today.");
        }

        if (r.Out && (a?.ClockIn is null || a.ClockOut is not null))
        {
            return HrmResult.Fail(a?.ClockOut is not null ? "time.already_out" : "time.not_in", a?.ClockOut is not null ? "You have already clocked out today." : "Clock in first.");
        }

        await ApplyAsync(today, [(AttendanceStatus.Present, e.Id, r.Out ? a!.ClockIn : time, r.Out ? time : null, a?.Note)], AttendanceSource.ClockIn, ct).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(e.Id);
    }

    /// <summary>Punches exported from a biometric device: matched on the employee's biometric id; first punch of a day in, last out.</summary>
    public async Task<BiometricImportResult> ImportBiometricAsync(BiometricImportRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var employees = await db.Set<Employee>().AsNoTracking().Where(e => !e.IsDeleted && e.BiometricId != null).ToListAsync(ct).ConfigureAwait(false);
        var byBio = employees.GroupBy(e => e.BiometricId!.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var punches = new List<(Guid Employee, DateTime At)>();
        var unknown = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var n = 0;
        foreach (var raw in (r.Csv ?? string.Empty).Split('\n'))
        {
            n++;
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var parts = line.Split([',', ';', '\t'], StringSplitOptions.TrimEntries);
            if (parts.Length < 2 || !TryParseStamp(parts, out var at))
            {
                if (n > 1)
                {
                    errors.Add($"Line {n}: {line}");
                }

                continue; // a header line
            }

            var bio = parts[0].Trim('"');
            if (!byBio.TryGetValue(bio, out var e))
            {
                unknown.Add(bio);
                continue;
            }

            punches.Add((e.Id, at));
        }

        var days = 0;
        foreach (var dayGroup in punches.GroupBy(p => DateOnly.FromDateTime(p.At)))
        {
            var date = dayGroup.Key;
            var existing = await db.Set<Attendance>().AsNoTracking().Where(a => a.Date == date).ToDictionaryAsync(a => a.EmployeeId, ct).ConfigureAwait(false);
            var entries = dayGroup.GroupBy(p => p.Employee).Select(g =>
            {
                var first = TimeOnly.FromDateTime(g.Min(p => p.At));
                var last = TimeOnly.FromDateTime(g.Max(p => p.At));
                if (existing.TryGetValue(g.Key, out var a) && a.ClockIn is { } oldIn)
                {
                    first = oldIn < first ? oldIn : first;
                    last = a.ClockOut is { } oldOut && oldOut > last ? oldOut : last;
                }

                return (AttendanceStatus.Present, g.Key, (TimeOnly?)first, last == first ? null : (TimeOnly?)last, (string?)null);
            }).ToList();
            await ApplyAsync(date, entries, AttendanceSource.Biometric, ct).ConfigureAwait(false);
            days += entries.Count;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new BiometricImportResult(punches.Count, days, unknown.ToList(), errors.Take(20).ToList());
    }

    private static readonly string[] StampFormats =
        ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm", "yyyy/MM/dd HH:mm:ss", "yyyy/MM/dd HH:mm", "yyyy-MM-ddTHH:mm:ss"];

    private static bool TryParseStamp(string[] parts, out DateTime at)
    {
        var a = parts[1].Trim('"');
        if (DateTime.TryParseExact(a, StampFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out at))
        {
            return true;
        }

        // Date and time in two columns.
        return parts.Length > 2 && DateTime.TryParseExact(a + " " + parts[2].Trim('"'), StampFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out at);
    }

    public async Task<IReadOnlyList<AttendanceReportRow>> MonthReportAsync(int year, int month, Guid? branchId, CancellationToken ct = default)
    {
        var from = new DateOnly(year, month, 1);
        var to = from.AddMonths(1).AddDays(-1);
        var employees = await OnStaff(from, to).Where(e => branchId == null || e.BranchId == branchId).OrderBy(e => e.FullName).ToListAsync(ct).ConfigureAwait(false);
        var ids = employees.Select(e => e.Id).ToList();
        var rows = (await db.Set<Attendance>().AsNoTracking().Where(a => a.Date >= from && a.Date <= to && ids.Contains(a.EmployeeId)).ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(a => a.EmployeeId);
        return employees.Select(e =>
        {
            var mine = rows[e.Id].ToList();
            int Count(AttendanceStatus s) => mine.Count(a => a.Status == s);
            return new AttendanceReportRow(e.Id, e.Code, e.FullName, Count(AttendanceStatus.Present), Count(AttendanceStatus.HalfDay), Count(AttendanceStatus.Absent),
                Count(AttendanceStatus.Leave), Count(AttendanceStatus.Holiday), mine.Sum(a => a.LateMinutes), mine.Sum(a => a.EarlyMinutes), mine.Sum(a => a.OvertimeMinutes));
        }).ToList();
    }

    // ---- leave ------------------------------------------------------------------------------

    public async Task<IReadOnlyList<LeaveTypeDto>> LeaveTypesAsync(CancellationToken ct = default) =>
        (await db.Set<LeaveType>().AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct).ConfigureAwait(false))
            .Select(t => new LeaveTypeDto(t.Id, t.Name, t.DaysPerYear, t.IsPaid, t.IsActive)).ToList();

    public async Task<HrmResult> SaveLeaveTypeAsync(Guid? id, SaveLeaveTypeRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var name = Clean(r.Name, 80);
        if (name is null || r.DaysPerYear is < 0 or > 366)
        {
            return HrmResult.Fail("leave.type_invalid", "Give a name and the days per year (0–366).");
        }

        if (await db.Set<LeaveType>().AnyAsync(t => t.Name == name && t.Id != id, ct).ConfigureAwait(false))
        {
            return HrmResult.Fail("leave.type_exists", "A leave type with this name already exists.");
        }

        var t = id is { } x ? await db.Set<LeaveType>().FirstOrDefaultAsync(t => t.Id == x, ct).ConfigureAwait(false) : null;
        if (id is not null && t is null)
        {
            return HrmResult.Fail("leave.type_not_found", "Leave type not found.");
        }

        if (t is null)
        {
            t = new LeaveType(name, r.DaysPerYear);
            db.Add(t);
        }

        (t.Name, t.DaysPerYear, t.IsPaid, t.IsActive) = (name, r.DaysPerYear, r.IsPaid, r.IsActive);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(t.Id);
    }

    public async Task<IReadOnlyList<LeaveDto>> LeavesAsync(int? status, Guid? employeeId, int? year, CancellationToken ct = default)
    {
        var q = db.Set<LeaveRequest>().AsNoTracking();
        if (status is { } s)
        {
            q = q.Where(l => (int)l.Status == s);
        }

        if (employeeId is { } e)
        {
            q = q.Where(l => l.EmployeeId == e);
        }

        if (year is { } y)
        {
            q = q.Where(l => l.Start.Year == y || l.End.Year == y);
        }

        var rows = await q.OrderByDescending(l => l.Start).Take(1000).ToListAsync(ct).ConfigureAwait(false);
        var empIds = rows.Select(r => r.EmployeeId).Distinct().ToList();
        var employees = await db.Set<Employee>().AsNoTracking().Where(x => empIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);
        var types = await db.Set<LeaveType>().AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct).ConfigureAwait(false);
        return rows.Select(l => new LeaveDto(l.Id, l.EmployeeId, employees.GetValueOrDefault(l.EmployeeId)?.Code ?? "", employees.GetValueOrDefault(l.EmployeeId)?.FullName ?? "",
            l.LeaveTypeId, types.GetValueOrDefault(l.LeaveTypeId) ?? "", l.AppliedOn, l.Start, l.End, l.Days, l.Reason, l.Remark, (int)l.Status, l.DecidedAtUtc)).ToList();
    }

    public async Task<HrmResult> SaveLeaveAsync(Guid? id, SaveLeaveRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.End < r.Start)
        {
            return HrmResult.Fail("leave.dates_invalid", "The leave cannot end before it starts.");
        }

        var type = await db.Set<LeaveType>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == r.LeaveTypeId && t.IsActive, ct).ConfigureAwait(false);
        if (type is null)
        {
            return HrmResult.Fail("leave.type_not_found", "Choose a leave type.");
        }

        if (!await db.Set<Employee>().AnyAsync(e => e.Id == r.EmployeeId && !e.IsDeleted, ct).ConfigureAwait(false))
        {
            return HrmResult.Fail("employee.not_found", "Employee not found.");
        }

        var l = id is { } x ? await db.Set<LeaveRequest>().FirstOrDefaultAsync(l => l.Id == x, ct).ConfigureAwait(false) : null;
        if (id is not null && (l is null || l.Status != LeaveStatus.Pending || l.EmployeeId != r.EmployeeId))
        {
            return HrmResult.Fail("leave.not_pending", "Only a pending request can be changed.");
        }

        if (await db.Set<LeaveRequest>().AnyAsync(o => o.EmployeeId == r.EmployeeId && o.Id != id && o.Status != LeaveStatus.Rejected && o.Start <= r.End && o.End >= r.Start, ct)
                .ConfigureAwait(false))
        {
            return HrmResult.Fail("leave.overlap", "This employee already has leave on some of these days.");
        }

        var days = AttendanceCalculator.LeaveDays(r.Start, r.End);
        if (type.DaysPerYear > 0)
        {
            var used = await db.Set<LeaveRequest>().AsNoTracking()
                .Where(o => o.EmployeeId == r.EmployeeId && o.LeaveTypeId == type.Id && o.Id != id && o.Status != LeaveStatus.Rejected && o.Start.Year == r.Start.Year)
                .SumAsync(o => o.Days, ct).ConfigureAwait(false);
            if (used + days > type.DaysPerYear)
            {
                return HrmResult.Fail("leave.over_balance", $"Only {Math.Max(0, type.DaysPerYear - used)} days of {type.Name} are left this year.");
            }
        }

        if (l is null)
        {
            l = new LeaveRequest(r.EmployeeId, r.LeaveTypeId, LocalToday, r.Start, r.End);
            db.Add(l);
        }

        (l.LeaveTypeId, l.Start, l.End, l.Days, l.Reason) = (r.LeaveTypeId, r.Start, r.End, days, Clean(r.Reason, 500));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(l.Id);
    }

    /// <summary>Approve (the days become leave on the attendance, except days already worked) or reject.</summary>
    public async Task<HrmResult> DecideLeaveAsync(Guid id, DecideLeaveRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var l = await db.Set<LeaveRequest>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (l is null || l.Status != LeaveStatus.Pending)
        {
            return HrmResult.Fail("leave.not_pending", "Only a pending request can be approved or rejected.");
        }

        (l.Status, l.Remark, l.DecidedBy, l.DecidedAtUtc) = (r.Approve ? LeaveStatus.Approved : LeaveStatus.Rejected, Clean(r.Remark, 500), actor.UserId, clock.UtcNow.UtcDateTime);
        if (r.Approve)
        {
            var existing = await db.Set<Attendance>().Where(a => a.EmployeeId == l.EmployeeId && a.Date >= l.Start && a.Date <= l.End).ToDictionaryAsync(a => a.Date, ct).ConfigureAwait(false);
            for (var d = l.Start; d <= l.End; d = d.AddDays(1))
            {
                if (existing.TryGetValue(d, out var a))
                {
                    if (a.ClockIn is null)
                    {
                        (a.Status, a.LateMinutes, a.EarlyMinutes, a.OvertimeMinutes) = (AttendanceStatus.Leave, 0, 0, 0);
                    }

                    continue;
                }

                db.Add(new Attendance(l.EmployeeId, d) { Status = AttendanceStatus.Leave, Source = AttendanceSource.Manual });
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(id);
    }

    /// <summary>Removes a pending or rejected request; an approved one is cancelled with its leave days on the attendance.</summary>
    public async Task<HrmResult> DeleteLeaveAsync(Guid id, CancellationToken ct = default)
    {
        var l = await db.Set<LeaveRequest>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (l is null)
        {
            return HrmResult.Fail("leave.not_found", "Leave request not found.");
        }

        if (l.Status == LeaveStatus.Approved)
        {
            db.RemoveRange(await db.Set<Attendance>()
                .Where(a => a.EmployeeId == l.EmployeeId && a.Date >= l.Start && a.Date <= l.End && a.Status == AttendanceStatus.Leave).ToListAsync(ct).ConfigureAwait(false));
        }

        db.Remove(l);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(id);
    }

    public async Task<IReadOnlyList<LeaveBalanceRow>> BalancesAsync(int year, CancellationToken ct = default)
    {
        var from = new DateOnly(year, 1, 1);
        var employees = await OnStaff(from, from.AddYears(1).AddDays(-1)).OrderBy(e => e.FullName).ToListAsync(ct).ConfigureAwait(false);
        var types = await db.Set<LeaveType>().AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Name).ToListAsync(ct).ConfigureAwait(false);
        var leaves = await db.Set<LeaveRequest>().AsNoTracking().Where(l => l.Start.Year == year && l.Status != LeaveStatus.Rejected).ToListAsync(ct).ConfigureAwait(false);
        return employees.SelectMany(e => types.Select(t =>
        {
            var mine = leaves.Where(l => l.EmployeeId == e.Id && l.LeaveTypeId == t.Id).ToList();
            var taken = mine.Where(l => l.Status == LeaveStatus.Approved).Sum(l => l.Days);
            var pending = mine.Where(l => l.Status == LeaveStatus.Pending).Sum(l => l.Days);
            return new LeaveBalanceRow(e.Id, e.Code, e.FullName, t.Id, t.Name, t.DaysPerYear, taken, pending, t.DaysPerYear == 0 ? 0 : t.DaysPerYear - taken - pending);
        })).ToList();
    }

    // ---- holidays ---------------------------------------------------------------------------

    public async Task<IReadOnlyList<HolidayDto>> HolidaysAsync(int? year, CancellationToken ct = default) =>
        (await db.Set<Holiday>().AsNoTracking().Where(h => year == null || h.Date.Year == year).OrderBy(h => h.Date).ToListAsync(ct).ConfigureAwait(false))
            .Select(h => new HolidayDto(h.Id, h.Date, h.EndDate, h.Occasion)).ToList();

    public async Task<HrmResult> SaveHolidayAsync(Guid? id, SaveHolidayRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var occasion = Clean(r.Occasion, 120);
        if (occasion is null || r.EndDate < r.Date)
        {
            return HrmResult.Fail("holiday.invalid", "Give the occasion and dates (the end not before the start).");
        }

        var h = id is { } x ? await db.Set<Holiday>().FirstOrDefaultAsync(h => h.Id == x, ct).ConfigureAwait(false) : null;
        if (id is not null && h is null)
        {
            return HrmResult.Fail("holiday.not_found", "Holiday not found.");
        }

        if (h is null)
        {
            h = new Holiday(r.Date, occasion);
            db.Add(h);
        }

        (h.Date, h.EndDate, h.Occasion) = (r.Date, r.EndDate == r.Date ? null : r.EndDate, occasion);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(h.Id);
    }

    public async Task<HrmResult> DeleteHolidayAsync(Guid id, CancellationToken ct = default)
    {
        var h = await db.Set<Holiday>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (h is null)
        {
            return HrmResult.Fail("holiday.not_found", "Holiday not found.");
        }

        db.Remove(h);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(id);
    }

    /// <summary>Adds the Mozambique public holidays once (startup) when no holiday exists yet.</summary>
    public async Task EnsureDefaultsAsync(CancellationToken ct = default)
    {
        if (await db.Set<Holiday>().AnyAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        var y = DateTime.Today.Year;
        (int M, int D, string Name)[] fixedDays =
        [
            (1, 1, "Dia da Fraternidade Universal"), (2, 3, "Dia dos Heróis Moçambicanos"), (4, 7, "Dia da Mulher Moçambicana"), (5, 1, "Dia Internacional dos Trabalhadores"),
            (6, 25, "Dia da Independência Nacional"), (9, 7, "Dia da Vitória"), (9, 25, "Dia das Forças Armadas de Libertação Nacional"), (10, 4, "Dia da Paz e Reconciliação"),
            (12, 25, "Dia da Família"),
        ];
        foreach (var (m, d, name) in fixedDays)
        {
            db.Add(new Holiday(new DateOnly(y, m, d), name));
        }

        db.AddRange(new LeaveType("Férias", 30), new LeaveType("Doença", 0), new LeaveType("Maternidade", 90), new LeaveType("Paternidade", 7),
            new LeaveType("Luto", 5), new LeaveType("Sem vencimento", 0) { IsPaid = false });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static string? Clean(string? s, int max)
    {
        var t = s?.Trim();
        return string.IsNullOrEmpty(t) ? null : t.Length > max ? t[..max] : t;
    }
}
