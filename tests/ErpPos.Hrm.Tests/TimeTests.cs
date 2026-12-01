using ErpPos.Hrm.Contracts;
using ErpPos.Hrm.Domain;
using ErpPos.Hrm.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Hrm.Tests;

/// <summary>Time (PHASE-07): late / early / overtime like erp-saas, leave with balances and approval, biometric import.</summary>
public sealed class TimeTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 3, 10); // a Tuesday
    private readonly ErpPosDbContext _db;
    private readonly TimeService _time;

    public TimeTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new HrmModel()]);
        _time = new TimeService(_db, new SystemClock(), new SystemActor());
        _time.EnsureDefaultsAsync().GetAwaiter().GetResult();
    }

    public void Dispose() => _db.Dispose();

    private async Task<Employee> Hire(string code, Action<Employee>? set = null)
    {
        var e = new Employee(code, "Employee " + code, Guid.NewGuid(), new DateOnly(2025, 1, 1));
        set?.Invoke(e);
        _db.Add(e);
        await _db.SaveChangesAsync();
        return e;
    }

    [Fact]
    public void OfficeHoursCountLateAfterGraceEarlyAndOvertime()
    {
        var e = new Employee("E1", "A", Guid.NewGuid(), Day) { GraceMinutes = 10 };
        var w = AttendanceCalculator.Window(e, [], new TimeSettings(), Day); // company 09:00–18:00
        Assert.Equal((5, 30, 0), AttendanceCalculator.Metrics(Day, new TimeOnly(9, 15), new TimeOnly(17, 30), w));
        Assert.Equal((0, 0, 45), AttendanceCalculator.Metrics(Day, new TimeOnly(9, 5), new TimeOnly(18, 45), w));
    }

    [Fact]
    public void NightShiftEndsNextDayAndDaysWithoutShiftAreFlexible()
    {
        var e = new Employee("E2", "B", Guid.NewGuid(), Day) { WorkSchedule = WorkSchedule.Shift };
        var roster = new[] { new WeeklyShift(e.Id, DayOfWeek.Tuesday) { Start = new TimeOnly(22, 0), End = new TimeOnly(6, 0), CrossesMidnight = true } };
        var w = AttendanceCalculator.Window(e, roster, new TimeSettings(), Day);
        Assert.Equal((0, 0, 30), AttendanceCalculator.Metrics(Day, new TimeOnly(21, 55), new TimeOnly(6, 30), w));
        Assert.Equal((10, 60, 0), AttendanceCalculator.Metrics(Day, new TimeOnly(22, 10), new TimeOnly(5, 0), w));
        var wednesday = AttendanceCalculator.Window(e, roster, new TimeSettings(), Day.AddDays(1));
        Assert.True(wednesday.Flexible);
    }

    [Fact]
    public async Task BulkAttendanceSavesMetricsAndTheDayShowsEveryone()
    {
        var a = await Hire("A1");
        var b = await Hire("B1");
        Assert.True((await _time.SaveAttendanceAsync(new SaveAttendanceRequest(Day,
            [new AttendanceEntry(a.Id, 0, new TimeOnly(9, 20), new TimeOnly(18, 30), null), new AttendanceEntry(b.Id, 1, null, null, "sick")]))).Success);
        var day = await _time.DayAsync(Day, null);
        var ra = day.Single(d => d.EmployeeId == a.Id);
        Assert.Equal((20, 0, 30), (ra.LateMinutes, ra.EarlyMinutes, ra.OvertimeMinutes));
        Assert.Equal(1, day.Single(d => d.EmployeeId == b.Id).Status);
        Assert.False((await _time.SaveAttendanceAsync(new SaveAttendanceRequest(Day, [new AttendanceEntry(a.Id, 0, null, null, null)]))).Success); // present needs a clock-in
    }

    [Fact]
    public async Task LeaveIsLimitedByTheYearlyDaysAndApprovalMarksTheDays()
    {
        var e = await Hire("L1");
        var vacation = (await _time.LeaveTypesAsync()).Single(t => t.Name == "Férias"); // 30 days
        var first = await _time.SaveLeaveAsync(null, new SaveLeaveRequest(e.Id, vacation.Id, new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 25), "trip"));
        Assert.True(first.Success, first.ErrorMessage);
        Assert.False((await _time.SaveLeaveAsync(null, new SaveLeaveRequest(e.Id, vacation.Id, new DateOnly(2026, 4, 20), new DateOnly(2026, 4, 22), null))).Success); // overlaps
        var tooMuch = await _time.SaveLeaveAsync(null, new SaveLeaveRequest(e.Id, vacation.Id, new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 10), null));
        Assert.Equal("leave.over_balance", tooMuch.ErrorCode); // 25 + 10 > 30

        Assert.True((await _time.DecideLeaveAsync(first.Id!.Value, new DecideLeaveRequest(true, "ok"))).Success);
        Assert.Equal(25, _db.Set<Attendance>().Count(a => a.EmployeeId == e.Id && a.Status == AttendanceStatus.Leave));
        var balance = (await _time.BalancesAsync(2026)).Single(b => b.EmployeeId == e.Id && b.LeaveTypeId == vacation.Id);
        Assert.Equal((30, 25, 5), (balance.Allowed, balance.Taken, balance.Left));

        Assert.True((await _time.DeleteLeaveAsync(first.Id.Value)).Success); // cancelled: the leave days go
        Assert.Equal(0, _db.Set<Attendance>().Count(a => a.EmployeeId == e.Id && a.Status == AttendanceStatus.Leave));
    }

    [Fact]
    public async Task BiometricPunchesBecomeFirstInLastOut()
    {
        var e = await Hire("Z1", x => x.BiometricId = "107");
        var csv = "id,time\n107,2026-03-10 08:58:00\n107,2026-03-10 12:30\n107,2026-03-10 18:10:00\n999,2026-03-10 09:00\n";
        var r = await _time.ImportBiometricAsync(new BiometricImportRequest(csv));
        Assert.Equal(3, r.Punches);
        Assert.Equal(["999"], r.Unknown);
        Assert.Empty(r.Errors);
        var a = _db.Set<Attendance>().Single(x => x.EmployeeId == e.Id);
        Assert.Equal((new TimeOnly(8, 58), new TimeOnly(18, 10), 10), (a.ClockIn, a.ClockOut!.Value, a.OvertimeMinutes));
        Assert.Equal(AttendanceSource.Biometric, a.Source);
    }
}
