using ErpPos.Hrm.Contracts;
using ErpPos.Hrm.Infrastructure;
using ErpPos.Identity.Api;
using ErpPos.Platform.Documents;
using ErpPos.Settings.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Hrm.Api;

/// <summary>Payroll API (PHASE-07). Reading needs hrm.payroll.view, setup and runs hrm.payroll.manage, approving and paying hrm.payroll.approve.</summary>
public static class PayrollEndpoints
{
    private static IResult Doc(RenderedDocument? doc, string name) => doc is null
        ? Results.NotFound()
        : Results.Ok(new RenderedDocumentDto(name, Convert.ToBase64String(doc.Pdf), doc.Pages.Select(Convert.ToBase64String).ToList(), doc.RasterDpi));

    public static IEndpointRouteBuilder MapPayrollEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(PayrollApi.Settings, async (PayrollService s, CancellationToken ct) =>
            Results.Ok(await s.GetSettingsAsync(ct).ConfigureAwait(false))).RequirePermission(PayrollPermissions.View);
        app.MapPut(PayrollApi.Settings, async (PayrollSettingsDto r, PayrollService s, CancellationToken ct) =>
            Results.Ok(await s.SaveSettingsAsync(r, ct).ConfigureAwait(false))).RequirePermission(PayrollPermissions.Manage);
        app.MapGet(PayrollApi.IrpsTable, async (DateOnly? on, PayrollService s, CancellationToken ct) =>
            Results.Ok(await s.IrpsTableAsync(on, ct).ConfigureAwait(false))).RequirePermission(PayrollPermissions.View);

        app.MapGet("/api/v1/hrm/payroll/salary/{employeeId:guid}", async (Guid employeeId, PayrollService s, CancellationToken ct) =>
            await s.GetSalaryAsync(employeeId, ct).ConfigureAwait(false) is { } x ? Results.Ok(x) : Results.NotFound()).RequirePermission(PayrollPermissions.View);
        app.MapPut("/api/v1/hrm/payroll/salary/{employeeId:guid}", async (Guid employeeId, SaveSalarySetupRequest r, PayrollService s, CancellationToken ct) =>
            Results.Ok(await s.SaveSalaryAsync(employeeId, r, ct).ConfigureAwait(false))).RequirePermission(PayrollPermissions.Manage);

        app.MapGet(PayrollApi.Runs, async (int? year, PayrollService s, CancellationToken ct) =>
            Results.Ok(await s.ListRunsAsync(year, ct).ConfigureAwait(false))).RequirePermission(PayrollPermissions.View);
        app.MapPost(PayrollApi.Runs, async (CreatePayrollRunRequest r, PayrollService s, CancellationToken ct) =>
            Results.Ok(await s.CreateRunAsync(r, ct).ConfigureAwait(false))).RequirePermission(PayrollPermissions.Manage);
        app.MapGet(PayrollApi.Runs + "/{id:guid}", async (Guid id, PayrollService s, CancellationToken ct) =>
            await s.GetRunAsync(id, ct).ConfigureAwait(false) is { } x ? Results.Ok(x) : Results.NotFound()).RequirePermission(PayrollPermissions.View);
        app.MapDelete(PayrollApi.Runs + "/{id:guid}", async (Guid id, PayrollService s, CancellationToken ct) =>
            Results.Ok(await s.DeleteRunAsync(id, ct).ConfigureAwait(false))).RequirePermission(PayrollPermissions.Manage);
        app.MapPost(PayrollApi.Runs + "/{id:guid}/recalculate", async (Guid id, PayrollService s, CancellationToken ct) =>
            Results.Ok(await s.RecalculateAsync(id, ct).ConfigureAwait(false))).RequirePermission(PayrollPermissions.Manage);
        app.MapPost(PayrollApi.Runs + "/{id:guid}/approve", async (Guid id, PayrollService s, CancellationToken ct) =>
            Results.Ok(await s.ApproveAsync(id, ct).ConfigureAwait(false))).RequirePermission(PayrollPermissions.Approve);
        app.MapPost(PayrollApi.Runs + "/{id:guid}/reopen", async (Guid id, PayrollService s, CancellationToken ct) =>
            Results.Ok(await s.ReopenAsync(id, ct).ConfigureAwait(false))).RequirePermission(PayrollPermissions.Approve);
        app.MapPost(PayrollApi.Runs + "/{id:guid}/pay", async (Guid id, PayPayrollRequest r, PayrollService s, CancellationToken ct) =>
            Results.Ok(await s.PayAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(PayrollPermissions.Approve);
        app.MapPost(PayrollApi.Runs + "/{id:guid}/pay-statutory", async (Guid id, PayStatutoryRequest r, PayrollService s, CancellationToken ct) =>
            Results.Ok(await s.PayStatutoryAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(PayrollPermissions.Approve);

        app.MapGet(PayrollApi.Runs + "/{id:guid}/print", async (Guid id, PayrollPrints p, CancellationToken ct) =>
            Doc(await p.RunAsync(id, ct).ConfigureAwait(false), $"payroll-{id:N}.pdf")).RequirePermission(PayrollPermissions.View);
        app.MapGet("/api/v1/hrm/payroll/payslips/{id:guid}/print", async (Guid id, PayrollPrints p, CancellationToken ct) =>
            Doc(await p.PayslipAsync(id, ct).ConfigureAwait(false), $"payslip-{id:N}.pdf")).RequirePermission(PayrollPermissions.View);
        app.MapGet(PayrollApi.TaxReport, async (int year, int month, PayrollService s, CancellationToken ct) =>
            Results.Ok(await s.TaxReportAsync(year, month, ct).ConfigureAwait(false))).RequirePermission(PayrollPermissions.View);
        app.MapGet(PayrollApi.TaxReportPrint, async (int year, int month, PayrollPrints p, CancellationToken ct) =>
            Doc(await p.TaxReportAsync(year, month, ct).ConfigureAwait(false), $"payroll-taxes-{year}-{month:00}.pdf")).RequirePermission(PayrollPermissions.View);
        return app;
    }
}
