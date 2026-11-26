using System.Security.Claims;
using ErpPos.Identity.Api;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Inventory.Api;

/// <summary>Variants, options, kits, recipes; the consumption resolver and the availability check.</summary>
public static class CompositionEndpoints
{
    public static IEndpointRouteBuilder MapCompositionEndpoints(this IEndpointRouteBuilder app)
    {
        const string Products = InventoryApi.Products + "/{id:guid}";

        app.MapGet(Products + "/composition", async (Guid id, CompositionService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } c ? Results.Ok(c) : Results.NotFound()).RequirePermission(InventoryPermissions.ProductsView);
        app.MapPut(Products + "/variants", async (Guid id, SaveVariantsRequest r, CompositionService s, CancellationToken ct) =>
            Results.Ok(await s.SaveVariantsAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(InventoryPermissions.ProductsManage);
        app.MapPut(Products + "/options", async (Guid id, SaveOptionsRequest r, CompositionService s, CancellationToken ct) =>
            Results.Ok(await s.SaveOptionsAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(InventoryPermissions.ProductsManage);
        app.MapPut(Products + "/kit", async (Guid id, SaveKitRequest r, CompositionService s, CancellationToken ct) =>
            Results.Ok(await s.SaveKitAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(InventoryPermissions.ProductsManage);
        app.MapPost(Products + "/recipes", async (Guid id, SaveRecipeRequest r, CompositionService s, CancellationToken ct) =>
            Results.Ok(await s.SaveRecipeAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(InventoryPermissions.ProductsManage);
        app.MapPost("/api/v1/inventory/recipes/{recipeId:guid}/approve", async (Guid recipeId, CompositionService s, CancellationToken ct) =>
            Results.Ok(await s.ApproveRecipeAsync(recipeId, ct).ConfigureAwait(false))).RequirePermission(InventoryPermissions.ProductsManage);

        app.MapPost(CompositionApi.Resolve, async (SaleLineRequest line, ConsumptionResolver resolver, CancellationToken ct) =>
            Results.Ok(await resolver.ResolveAsync(line, ct).ConfigureAwait(false))).RequirePermission(InventoryPermissions.ProductsView);

        // The warehouses checked: the ones asked for (that the user may sell from), or all the user may sell from.
        app.MapPost(CompositionApi.Availability, async (AvailabilityRequest r, HttpContext http, InventorySetupService setup, ConsumptionResolver resolver, CancellationToken ct) =>
        {
            if (PermissionEndpoints.CurrentUserId(http) is not { } user)
            {
                return Results.Unauthorized();
            }

            var isAdmin = http.User.HasClaim(ClaimTypes.Role, "admin");
            var warehouses = (await setup.ListWarehousesAsync(ct: ct).ConfigureAwait(false)).Where(w => w.IsActive && w.AllowSales).Select(w => w.Id).ToHashSet();
            var mine = (await setup.WarehousesForUserAsync(user, isAdmin, ct).ConfigureAwait(false)).Where(w => isAdmin || w.CanSell).Select(w => w.WarehouseId)
                .Where(warehouses.Contains).ToList();
            var asked = r.WarehouseIds is { Count: > 0 } ids ? mine.Where(ids.Contains).ToList() : mine;
            var (resolved, list) = await resolver.AvailabilityAsync(r.Line, asked, ct).ConfigureAwait(false);
            return resolved.Success ? Results.Ok(list) : Results.Ok(resolved);
        }).RequirePermission(StockPermissions.View);

        return app;
    }
}
