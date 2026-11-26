using ErpPos.Identity.Api;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Documents;
using ErpPos.Settings.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Inventory.Api;

/// <summary>Inventory prints. Documents outside the caller's warehouses are "not found".</summary>
public static class PrintEndpoints
{
    public static IEndpointRouteBuilder MapInventoryPrintEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(InventoryPrintApi.StockList, async (Guid? warehouseId, string? q, HttpContext http, InventorySetupService setup, InventoryPrints prints, CancellationToken ct) =>
        {
            var allowed = await StockEndpoints.AllowedAsync(http, setup, warehouseId, needReceive: false, ct).ConfigureAwait(false);
            return Dto(await prints.StockListAsync(allowed, warehouseId is not null, q, ct).ConfigureAwait(false), "stock-list");
        }).RequirePermission(StockPermissions.View);

        app.MapGet("/api/v1/inventory/print/receipts/{id:guid}", async (Guid id, HttpContext http, InventorySetupService setup, InventoryPrints prints, CancellationToken ct) =>
            Dto(await prints.ReceiptAsync(id, await Mine(http, setup, ct).ConfigureAwait(false), ct).ConfigureAwait(false), "receipt"))
            .RequirePermission(StockPermissions.View);

        app.MapGet("/api/v1/inventory/print/adjustments/{id:guid}", async (Guid id, HttpContext http, InventorySetupService setup, InventoryPrints prints, CancellationToken ct) =>
            Dto(await prints.AdjustmentAsync(id, await Mine(http, setup, ct).ConfigureAwait(false), ct).ConfigureAwait(false), "adjustment"))
            .RequirePermission(StockPermissions.View);

        app.MapGet("/api/v1/inventory/print/transfers/{id:guid}", async (Guid id, HttpContext http, InventorySetupService setup, InventoryPrints prints, CancellationToken ct) =>
            Dto(await prints.TransferAsync(id, await Mine(http, setup, ct).ConfigureAwait(false), ct).ConfigureAwait(false), "transfer"))
            .RequirePermission(StockPermissions.View);

        app.MapGet("/api/v1/inventory/print/counts/{id:guid}", async (Guid id, bool? blind, HttpContext http, InventorySetupService setup, InventoryPrints prints, CancellationToken ct) =>
            Dto(await prints.CountAsync(id, blind ?? true, await Mine(http, setup, ct).ConfigureAwait(false), ct).ConfigureAwait(false), "count"))
            .RequirePermission(StockPermissions.View);

        app.MapPost(InventoryPrintApi.Labels, async (PrintLabelsRequest r, InventoryPrints prints, CancellationToken ct) =>
            Dto(await prints.LabelsAsync(r.Lines, ct).ConfigureAwait(false), "labels"))
            .RequirePermission(InventoryPermissions.ProductsView);

        return app;
    }

    private static Task<IReadOnlyCollection<Guid>> Mine(HttpContext http, InventorySetupService setup, CancellationToken ct) =>
        StockEndpoints.AllowedAsync(http, setup, null, needReceive: false, ct);

    private static IResult Dto(RenderedDocument? doc, string name) => doc is null
        ? Results.NotFound()
        : Results.Ok(new RenderedDocumentDto($"{name}.pdf", Convert.ToBase64String(doc.Pdf), doc.Pages.Select(Convert.ToBase64String).ToList(), doc.RasterDpi));
}
