using ErpPos.Identity.Api;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Sales.Api;

/// <summary>Sales documents (Phase 3 part 3): quotation → invoice → delivery note → credit note, customer receipts and statements.</summary>
public static class SalesDocEndpoints
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    public static IEndpointRouteBuilder MapSalesDocEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(SalesDocApi.Documents, async (int? type, int? status, Guid? customerId, DateOnly? from, DateOnly? to, string? q, SalesDocService s, CancellationToken ct) =>
        {
            var end = to ?? Today;
            return Results.Ok(await s.ListAsync(type, status, customerId, from ?? end.AddDays(-90), end, q, ct).ConfigureAwait(false));
        }).RequirePermission(SalesDocPermissions.View);
        app.MapGet("/api/v1/sales/documents/{id:guid}", async (Guid id, SalesDocService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } d ? Results.Ok(d) : Results.NotFound()).RequirePermission(SalesDocPermissions.View);
        app.MapPost(SalesDocApi.Documents, async (SaveSalesDocumentRequest r, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.SaveDraftAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);
        app.MapPut("/api/v1/sales/documents/{id:guid}", async (Guid id, SaveSalesDocumentRequest r, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.SaveDraftAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);
        app.MapPost("/api/v1/sales/documents/{id:guid}/issue", async (Guid id, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.IssueAsync(id, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);
        app.MapPost("/api/v1/sales/documents/{id:guid}/convert", async (Guid id, ConvertSalesRequest r, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.ConvertAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);
        app.MapPost("/api/v1/sales/documents/{id:guid}/void", async (Guid id, VoidSalesRequest r, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.VoidAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);
        app.MapGet("/api/v1/sales/documents/{id:guid}/print", async (Guid id, SalesDocPrints prints, CancellationToken ct) =>
            await prints.PrintAsync(id, ct).ConfigureAwait(false) is { } doc ? Results.Ok(Dto(doc, $"sales-{id:N}")) : Results.NotFound())
            .RequirePermission(SalesDocPermissions.View);

        app.MapGet(SalesDocApi.Receipts, async (Guid? customerId, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.ReceiptsAsync(customerId, ct).ConfigureAwait(false))).RequireAnyPermission(SalesDocPermissions.View, SalesDocPermissions.Receive);
        app.MapPost(SalesDocApi.Receipts, async (CreateCustomerReceiptRequest r, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.ReceiveAsync(r, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Receive);
        app.MapPost("/api/v1/sales/receipts/{id:guid}/void", async (Guid id, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.VoidReceiptAsync(id, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Receive);

        app.MapGet("/api/v1/sales/customers/{id:guid}/statement", async (Guid id, SalesDocService s, CancellationToken ct) =>
            await s.StatementAsync(id, ct).ConfigureAwait(false) is { } st ? Results.Ok(st) : Results.NotFound())
            .RequireAnyPermission(SalesDocPermissions.View, SalesPermissions.CustomersView);
        app.MapGet("/api/v1/sales/customers/{id:guid}/statement/print", async (Guid id, SalesDocPrints prints, CancellationToken ct) =>
            await prints.StatementAsync(id, ct).ConfigureAwait(false) is { } doc ? Results.Ok(Dto(doc, $"statement-{id:N}")) : Results.NotFound())
            .RequireAnyPermission(SalesDocPermissions.View, SalesPermissions.CustomersView);
        return app;
    }

    private static ErpPos.Settings.Contracts.RenderedDocumentDto Dto(ErpPos.Platform.Documents.RenderedDocument doc, string name) =>
        new($"{name}.pdf", Convert.ToBase64String(doc.Pdf), doc.Pages.Select(Convert.ToBase64String).ToList(), doc.RasterDpi);
}
