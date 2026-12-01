using ErpPos.Hrm.Contracts;
using ErpPos.Hrm.Infrastructure;
using ErpPos.Identity.Api;
using ErpPos.Platform.Documents;
using ErpPos.Settings.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Hrm.Api;

/// <summary>Time API (PHASE-07): attendance, schedules, leave, holidays. Clock in / out needs only a login linked to an employee.</summary>
public static class TimeEndpoints
{
    private static IResult Doc(RenderedDocument doc, string name) =>
        Results.Ok(new RenderedDocumentDto(name, Convert.ToBase64String(doc.Pdf), doc.Pages.Select(Convert.ToBase64String).ToList(), doc.RasterDpi));

    public static IEndpointRouteBuilder MapTimeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(TimeApi.Settings, async (TimeService s, CancellationToken ct) => Results.Ok(await s.GetSettingsAsync(ct).ConfigureAwait(false)))
            .RequirePermission(TimePermissions.View);
        app.MapPut(TimeApi.Settings, async (TimeSettingsDto r, TimeService s, CancellationToken ct) => Results.Ok(await s.SaveSettingsAsync(r, ct).ConfigureAwait(false)))
            .RequirePermission(TimePermissions.Manage);

        app.MapGet("/api/v1/hrm/time/schedule/{employeeId:guid}", async (Guid employeeId, TimeService s, CancellationToken ct) =>
            await s.GetScheduleAsync(employeeId, ct).ConfigureAwait(false) is { } x ? Results.Ok(x) : Results.NotFound()).RequirePermission(TimePermissions.View);
        app.MapPut("/api/v1/hrm/time/schedule/{employeeId:guid}", async (Guid employeeId, ScheduleDto r, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.SaveScheduleAsync(employeeId, r, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.Manage);

        // Import and report before the plain route, so their paths are not read as something else.
        app.MapPost(TimeApi.BiometricImport, async (BiometricImportRequest r, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.ImportBiometricAsync(r, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.Manage);
        app.MapGet(TimeApi.MonthReport, async (int year, int month, Guid? branchId, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.MonthReportAsync(year, month, branchId, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.View);
        app.MapGet(TimeApi.MonthReportPrint, async (int year, int month, Guid? branchId, TimePrints p, CancellationToken ct) =>
            Doc(await p.MonthReportAsync(year, month, branchId, ct).ConfigureAwait(false), $"attendance-{year}-{month:00}.pdf")).RequirePermission(TimePermissions.View);
        app.MapGet(TimeApi.Attendance, async (DateOnly date, Guid? branchId, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.DayAsync(date, branchId, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.View);
        app.MapPost(TimeApi.Attendance, async (SaveAttendanceRequest r, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAttendanceAsync(r, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.Manage);
        app.MapPost(TimeApi.Clock, async (ClockRequest r, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.ClockAsync(r, ct).ConfigureAwait(false))).RequireAuthorization();

        app.MapGet(TimeApi.LeaveTypes, async (TimeService s, CancellationToken ct) => Results.Ok(await s.LeaveTypesAsync(ct).ConfigureAwait(false)))
            .RequirePermission(TimePermissions.View);
        app.MapPost(TimeApi.LeaveTypes, async (SaveLeaveTypeRequest r, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.SaveLeaveTypeAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.Manage);
        app.MapPut(TimeApi.LeaveTypes + "/{id:guid}", async (Guid id, SaveLeaveTypeRequest r, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.SaveLeaveTypeAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.Manage);

        app.MapGet(TimeApi.LeaveBalances, async (int year, TimeService s, CancellationToken ct) => Results.Ok(await s.BalancesAsync(year, ct).ConfigureAwait(false)))
            .RequirePermission(TimePermissions.View);
        app.MapGet(TimeApi.LeaveReportPrint, async (int year, TimePrints p, CancellationToken ct) =>
            Doc(await p.LeaveReportAsync(year, ct).ConfigureAwait(false), $"leave-{year}.pdf")).RequirePermission(TimePermissions.View);
        app.MapGet(TimeApi.Leaves, async (int? status, Guid? employeeId, int? year, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.LeavesAsync(status, employeeId, year, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.View);
        app.MapPost(TimeApi.Leaves, async (SaveLeaveRequest r, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.SaveLeaveAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.Manage);
        app.MapPut(TimeApi.Leaves + "/{id:guid}", async (Guid id, SaveLeaveRequest r, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.SaveLeaveAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.Manage);
        app.MapDelete(TimeApi.Leaves + "/{id:guid}", async (Guid id, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.DeleteLeaveAsync(id, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.ApproveLeave);
        app.MapPost(TimeApi.Leaves + "/{id:guid}/decide", async (Guid id, DecideLeaveRequest r, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.DecideLeaveAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.ApproveLeave);

        app.MapGet(TimeApi.Holidays, async (int? year, TimeService s, CancellationToken ct) => Results.Ok(await s.HolidaysAsync(year, ct).ConfigureAwait(false)))
            .RequirePermission(TimePermissions.View);
        app.MapPost(TimeApi.Holidays, async (SaveHolidayRequest r, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.SaveHolidayAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.Manage);
        app.MapPut(TimeApi.Holidays + "/{id:guid}", async (Guid id, SaveHolidayRequest r, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.SaveHolidayAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.Manage);
        app.MapDelete(TimeApi.Holidays + "/{id:guid}", async (Guid id, TimeService s, CancellationToken ct) =>
            Results.Ok(await s.DeleteHolidayAsync(id, ct).ConfigureAwait(false))).RequirePermission(TimePermissions.Manage);
        return app;
    }
}
