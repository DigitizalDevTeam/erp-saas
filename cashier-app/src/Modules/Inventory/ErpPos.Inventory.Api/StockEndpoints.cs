using System.Security.Claims;
using ErpPos.Identity.Api;
using ErpPos.Identity.Domain;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Api;

/// <summary>Stock: on-hand list, ledger, receipts and adjustments. Everything is limited to the caller's warehouses.</summary>
public static class StockEndpoints
{
    public static IEndpointRouteBuilder MapStockEndpoints(this IEndpointRouteBuilder app)
    {
        // Ledger vs balances, on demand (the same check runs every night). Empty list = consistent.
        app.MapGet(StockApi.Check, async (StockService stock, CancellationToken ct) =>
            Results.Ok(await stock.FindDifferencesAsync(ct).ConfigureAwait(false))).RequirePermission(InventoryPermissions.Setup);

        app.MapGet(StockApi.Stock, async (Guid? warehouseId, string? q, bool? onlyWithStock, HttpContext http, InventorySetupService setup, StockDocumentService docs, CancellationToken ct) =>
        {
            var allowed = await AllowedAsync(http, setup, warehouseId, needReceive: false, ct).ConfigureAwait(false);
            return Results.Ok(await docs.StockAsync(allowed, q, onlyWithStock ?? true, ct).ConfigureAwait(false));
        }).RequirePermission(StockPermissions.View);

        app.MapGet(StockApi.Lots, async (Guid productId, Guid warehouseId, StockDocumentService docs, CancellationToken ct) =>
            Results.Ok(await docs.LotsAsync(productId, warehouseId, ct).ConfigureAwait(false))).RequirePermission(StockPermissions.View);

        app.MapGet(StockApi.Serials, async (Guid productId, Guid warehouseId, StockDocumentService docs, CancellationToken ct) =>
            Results.Ok(await docs.SerialsAsync(productId, warehouseId, ct).ConfigureAwait(false))).RequirePermission(StockPermissions.View);

        app.MapGet(StockApi.Movements, async (Guid productId, Guid? warehouseId, DateOnly? fromDate, DateOnly? toDate, HttpContext http,
            InventorySetupService setup, StockDocumentService docs, ErpPosDbContext db, CancellationToken ct) =>
        {
            var allowed = await AllowedAsync(http, setup, warehouseId, needReceive: false, ct).ConfigureAwait(false);
            return Results.Ok(await docs.MovementsAsync(productId, allowed, fromDate, toDate,
                async ids => await db.Set<User>().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct).ConfigureAwait(false),
                ct).ConfigureAwait(false));
        }).RequirePermission(StockPermissions.View);

        // ---- receipts ----
        app.MapGet(StockApi.Receipts, async (HttpContext http, InventorySetupService setup, StockDocumentService docs, CancellationToken ct) =>
            Results.Ok(await docs.ListReceiptsAsync(await AllowedAsync(http, setup, null, false, ct).ConfigureAwait(false), ct).ConfigureAwait(false)))
            .RequirePermission(StockPermissions.View);
        app.MapPost(StockApi.Receipts, async (CreateReceiptRequest r, HttpContext http, InventorySetupService setup, StockDocumentService docs, CancellationToken ct) =>
            (await AllowedAsync(http, setup, r.WarehouseId, needReceive: true, ct).ConfigureAwait(false)).Count == 0
                ? Results.Ok(InventoryResult.Fail("document.no_access", "You may not receive stock into this warehouse."))
                : Results.Ok(await docs.CreateReceiptAsync(r, ct).ConfigureAwait(false)))
            .RequirePermission(StockPermissions.Receive);
        app.MapPost(StockApi.Receipts + "/{id:guid}/void", async (Guid id, StockDocumentService docs, CancellationToken ct) =>
            Results.Ok(await docs.VoidAsync(StockDocumentService.ReceiptSource, id, ct).ConfigureAwait(false)))
            .RequireAction(StockPermissions.Adjust);

        // ---- adjustments (sensitive: "with approval" users send a manager approval) ----
        app.MapGet(StockApi.Adjustments, async (HttpContext http, InventorySetupService setup, StockDocumentService docs, CancellationToken ct) =>
            Results.Ok(await docs.ListAdjustmentsAsync(await AllowedAsync(http, setup, null, false, ct).ConfigureAwait(false), ct).ConfigureAwait(false)))
            .RequirePermission(StockPermissions.View);
        app.MapPost(StockApi.Adjustments, async (CreateAdjustmentRequest r, HttpContext http, InventorySetupService setup, StockDocumentService docs, CancellationToken ct) =>
        {
            if ((await AllowedAsync(http, setup, r.WarehouseId, needReceive: false, ct).ConfigureAwait(false)).Count == 0)
            {
                return Results.Ok(InventoryResult.Fail("document.no_access", "You don't work with this warehouse."));
            }

            Guid? approval = Guid.TryParse(http.Request.Headers[PermissionEndpoints.ApprovalHeader].ToString(), out var a) ? a : null;
            return Results.Ok(await docs.CreateAdjustmentAsync(r, approval, ct).ConfigureAwait(false));
        }).RequireAction(StockPermissions.Adjust);
        app.MapPost(StockApi.Adjustments + "/{id:guid}/void", async (Guid id, StockDocumentService docs, CancellationToken ct) =>
            Results.Ok(await docs.VoidAsync(StockDocumentService.AdjustmentSource, id, ct).ConfigureAwait(false)))
            .RequireAction(StockPermissions.Adjust);

        return app;
    }

    /// <summary>The warehouses the caller may use (admins: all). With <paramref name="only"/>: that one, if allowed.</summary>
    internal static async Task<IReadOnlyCollection<Guid>> AllowedAsync(HttpContext http, InventorySetupService setup, Guid? only, bool needReceive, CancellationToken ct)
    {
        if (PermissionEndpoints.CurrentUserId(http) is not { } user)
        {
            return [];
        }

        var isAdmin = http.User.HasClaim(ClaimTypes.Role, "admin");
        var mine = await setup.WarehousesForUserAsync(user, isAdmin, ct).ConfigureAwait(false);
        var ids = mine.Where(w => !needReceive || isAdmin || w.CanReceive).Select(w => w.WarehouseId).ToList();
        return only is { } one ? ids.Where(id => id == one).ToList() : ids;
    }
}
