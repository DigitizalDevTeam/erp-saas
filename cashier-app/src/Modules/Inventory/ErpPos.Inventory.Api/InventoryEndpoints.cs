using System.Security.Claims;
using ErpPos.Identity.Api;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Inventory.Api;

/// <summary>Inventory API. Products: view / manage; master data and warehouse access: setup.</summary>
public static class InventoryEndpoints
{
    public static IEndpointRouteBuilder MapInventoryEndpoints(this IEndpointRouteBuilder app)
    {
        const string View = InventoryPermissions.ProductsView;
        const string Manage = InventoryPermissions.ProductsManage;
        const string Setup = InventoryPermissions.Setup;

        // ---- products ----
        app.MapGet(InventoryApi.ProductByBarcode, async (string value, ProductService s, CancellationToken ct) =>
            await s.FindByBarcodeAsync(value, ct).ConfigureAwait(false) is { } p ? Results.Ok(p) : Results.NotFound());
        app.MapGet(InventoryApi.Products, async (string? q, Guid? categoryId, int? kind, bool? includeInactive, ProductService s, CancellationToken ct) =>
            Results.Ok(await s.ListAsync(q, categoryId, kind, includeInactive ?? false, ct).ConfigureAwait(false))).RequirePermission(View);
        app.MapGet(InventoryApi.Products + "/{id:guid}", async (Guid id, ProductService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } p ? Results.Ok(p) : Results.NotFound()).RequirePermission(View);
        app.MapPost(InventoryApi.Products, async (SaveProductRequest r, ProductService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(Manage);
        app.MapPut(InventoryApi.Products + "/{id:guid}", async (Guid id, SaveProductRequest r, ProductService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(Manage);

        // ---- units, conversions, categories (read by every product screen) ----
        app.MapGet(InventoryApi.Units, async (InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.ListUnitsAsync(ct).ConfigureAwait(false)));
        app.MapPost(InventoryApi.Units, async (SaveUnitRequest r, InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveUnitAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(Setup);
        app.MapPut(InventoryApi.Units + "/{id:guid}", async (Guid id, SaveUnitRequest r, InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveUnitAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(Setup);

        app.MapGet(InventoryApi.Conversions, async (Guid? productId, InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.ListConversionsAsync(productId, ct).ConfigureAwait(false)));
        app.MapPost(InventoryApi.Conversions, async (SaveUnitConversionRequest r, InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveConversionAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(Setup);
        app.MapPut(InventoryApi.Conversions + "/{id:guid}", async (Guid id, SaveUnitConversionRequest r, InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveConversionAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(Setup);

        app.MapGet(InventoryApi.Categories, async (InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.ListCategoriesAsync(ct).ConfigureAwait(false)));
        app.MapPost(InventoryApi.Categories, async (SaveCategoryRequest r, InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveCategoryAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(Setup);
        app.MapPut(InventoryApi.Categories + "/{id:guid}", async (Guid id, SaveCategoryRequest r, InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveCategoryAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(Setup);

        // ---- warehouses, bins, access ----
        app.MapGet(InventoryApi.Warehouses, async (InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.ListWarehousesAsync(ct: ct).ConfigureAwait(false)));
        app.MapPost(InventoryApi.Warehouses, async (SaveWarehouseRequest r, InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveWarehouseAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(Setup);
        app.MapPut(InventoryApi.Warehouses + "/{id:guid}", async (Guid id, SaveWarehouseRequest r, InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveWarehouseAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(Setup);

        app.MapGet(InventoryApi.Bins, async (Guid warehouseId, InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.ListBinsAsync(warehouseId, ct).ConfigureAwait(false)));
        app.MapPost(InventoryApi.Bins, async (SaveBinRequest r, InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveBinAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(Setup);
        app.MapPut(InventoryApi.Bins + "/{id:guid}", async (Guid id, SaveBinRequest r, InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveBinAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(Setup);

        app.MapGet(InventoryApi.UserWarehouses + "/{userId:guid}", async (Guid userId, InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.ListUserWarehousesAsync(userId, ct).ConfigureAwait(false))).RequirePermission(Setup);
        app.MapPut(InventoryApi.UserWarehouses + "/{userId:guid}", async (Guid userId, SaveUserWarehousesRequest r, InventorySetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveUserWarehousesAsync(userId, r, ct).ConfigureAwait(false))).RequirePermission(Setup);

        app.MapGet(InventoryApi.MyWarehouses, async (HttpContext http, InventorySetupService s, CancellationToken ct) =>
            PermissionEndpoints.CurrentUserId(http) is { } user
                ? Results.Ok(await s.WarehousesForUserAsync(user, http.User.IsInRole("admin") || http.User.HasClaim(ClaimTypes.Role, "admin"), ct).ConfigureAwait(false))
                : Results.Unauthorized());

        return app;
    }
}
