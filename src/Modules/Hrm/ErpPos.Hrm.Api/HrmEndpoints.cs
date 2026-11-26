using ErpPos.Hrm.Contracts;
using ErpPos.Hrm.Infrastructure;
using ErpPos.Identity.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Hrm.Api;

/// <summary>Employee core API. Reading needs hrm.employees.view, changes hrm.employees.manage, setup lists hrm.setup.manage.</summary>
public static class HrmEndpoints
{
    public static IEndpointRouteBuilder MapHrmEndpoints(this IEndpointRouteBuilder app)
    {
        // Lookup first, so "/lookup" is not taken for an id.
        app.MapGet(HrmApi.Lookup, async (Guid? branchId, IEmployeeDirectory directory, CancellationToken ct) =>
            Results.Ok(await directory.ListActiveAsync(branchId, ct).ConfigureAwait(false)));

        app.MapGet(HrmApi.Employees, async (string? q, Guid? branchId, Guid? departmentId, bool? includeInactive, EmployeeService s, CancellationToken ct) =>
            Results.Ok(await s.ListAsync(q, branchId, departmentId, includeInactive ?? false, ct).ConfigureAwait(false)))
            .RequirePermission(HrmPermissions.View);
        app.MapGet(HrmApi.Employees + "/{id:guid}", async (Guid id, EmployeeService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } e ? Results.Ok(e) : Results.NotFound())
            .RequirePermission(HrmPermissions.View);
        app.MapPost(HrmApi.Employees, async (SaveEmployeeRequest r, EmployeeService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(null, r, ct).ConfigureAwait(false)))
            .RequirePermission(HrmPermissions.Manage);
        app.MapPut(HrmApi.Employees + "/{id:guid}", async (Guid id, SaveEmployeeRequest r, EmployeeService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(id, r, ct).ConfigureAwait(false)))
            .RequirePermission(HrmPermissions.Manage);

        app.MapGet(HrmApi.Employees + "/{id:guid}/documents", async (Guid id, EmployeeService s, CancellationToken ct) =>
            Results.Ok(await s.ListDocumentsAsync(id, ct).ConfigureAwait(false)))
            .RequirePermission(HrmPermissions.View);
        app.MapPost(HrmApi.Employees + "/{id:guid}/documents", async (Guid id, UploadEmployeeDocumentRequest r, EmployeeService s, CancellationToken ct) =>
            Results.Ok(await s.UploadDocumentAsync(id, r, ct).ConfigureAwait(false)))
            .RequirePermission(HrmPermissions.Manage);
        app.MapGet(HrmApi.Employees + "/{id:guid}/documents/{documentId:guid}", async (Guid id, Guid documentId, EmployeeService s, CancellationToken ct) =>
            await s.ReadDocumentAsync(id, documentId, ct).ConfigureAwait(false) is { } f ? Results.File(f.Bytes, f.ContentType, f.FileName) : Results.NotFound())
            .RequirePermission(HrmPermissions.View);
        app.MapDelete(HrmApi.Employees + "/{id:guid}/documents/{documentId:guid}", async (Guid id, Guid documentId, EmployeeService s, CancellationToken ct) =>
            Results.Ok(await s.DeleteDocumentAsync(id, documentId, ct).ConfigureAwait(false)))
            .RequirePermission(HrmPermissions.Manage);

        // Setup lists: anyone who sees employees may read them (form pickers).
        app.MapGet(HrmApi.Departments, async (HrmSetupService s, CancellationToken ct) =>
            Results.Ok(await s.ListDepartmentsAsync(ct).ConfigureAwait(false))).RequirePermission(HrmPermissions.View);
        app.MapPost(HrmApi.Departments, async (SaveDepartmentRequest r, HrmSetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveDepartmentAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(HrmPermissions.Setup);
        app.MapPut(HrmApi.Departments + "/{id:guid}", async (Guid id, SaveDepartmentRequest r, HrmSetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveDepartmentAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(HrmPermissions.Setup);

        app.MapGet(HrmApi.Designations, async (HrmSetupService s, CancellationToken ct) =>
            Results.Ok(await s.ListDesignationsAsync(ct).ConfigureAwait(false))).RequirePermission(HrmPermissions.View);
        app.MapPost(HrmApi.Designations, async (SaveDesignationRequest r, HrmSetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveDesignationAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(HrmPermissions.Setup);
        app.MapPut(HrmApi.Designations + "/{id:guid}", async (Guid id, SaveDesignationRequest r, HrmSetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveDesignationAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(HrmPermissions.Setup);

        app.MapGet(HrmApi.DocumentTypes, async (HrmSetupService s, CancellationToken ct) =>
            Results.Ok(await s.ListDocumentTypesAsync(ct).ConfigureAwait(false))).RequirePermission(HrmPermissions.View);
        app.MapPost(HrmApi.DocumentTypes, async (SaveDocumentTypeRequest r, HrmSetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveDocumentTypeAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(HrmPermissions.Setup);
        app.MapPut(HrmApi.DocumentTypes + "/{id:guid}", async (Guid id, SaveDocumentTypeRequest r, HrmSetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveDocumentTypeAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(HrmPermissions.Setup);

        return app;
    }
}
