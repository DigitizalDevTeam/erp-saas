using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Infrastructure;
using ErpPos.Identity.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Accounting.Api;

/// <summary>Fixed assets (PHASE-06 module 16): categories, locations, register, acquisition, depreciation runs, events, disposal.</summary>
public static class AssetEndpoints
{
    public static IEndpointRouteBuilder MapAssetEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(AssetApi.Categories, async (FixedAssetService s, CancellationToken ct) => Results.Ok(await s.CategoriesAsync(ct).ConfigureAwait(false)))
            .RequirePermission(AssetPermissions.View);
        app.MapPost(AssetApi.Categories, async (SaveAssetCategoryRequest r, FixedAssetService s, CancellationToken ct) =>
            Results.Ok(await s.SaveCategoryAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(AssetPermissions.Manage);
        app.MapPut("/api/v1/assets/categories/{id:guid}", async (Guid id, SaveAssetCategoryRequest r, FixedAssetService s, CancellationToken ct) =>
            Results.Ok(await s.SaveCategoryAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(AssetPermissions.Manage);

        app.MapGet(AssetApi.Locations, async (FixedAssetService s, CancellationToken ct) => Results.Ok(await s.LocationsAsync(ct).ConfigureAwait(false)))
            .RequirePermission(AssetPermissions.View);
        app.MapPost(AssetApi.Locations, async (SaveAssetLocationRequest r, FixedAssetService s, CancellationToken ct) =>
            Results.Ok(await s.SaveLocationAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(AssetPermissions.Manage);
        app.MapPut("/api/v1/assets/locations/{id:guid}", async (Guid id, SaveAssetLocationRequest r, FixedAssetService s, CancellationToken ct) =>
            Results.Ok(await s.SaveLocationAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(AssetPermissions.Manage);

        app.MapGet(AssetApi.Runs, async (FixedAssetService s, CancellationToken ct) => Results.Ok(await s.RunsAsync(ct).ConfigureAwait(false)))
            .RequirePermission(AssetPermissions.View);
        app.MapPost(AssetApi.Runs, async (DepreciationRunRequest r, FixedAssetService s, CancellationToken ct) =>
            Results.Ok(await s.RunAsync(r, ct).ConfigureAwait(false))).RequirePermission(AssetPermissions.Manage);

        app.MapGet(AssetApi.Assets, async (int? status, Guid? categoryId, string? q, FixedAssetService s, CancellationToken ct) =>
            Results.Ok(await s.ListAsync(status, categoryId, q, ct).ConfigureAwait(false))).RequirePermission(AssetPermissions.View);
        app.MapPost(AssetApi.Assets, async (SaveAssetRequest r, FixedAssetService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(AssetPermissions.Manage);
        app.MapGet("/api/v1/assets/{id:guid}", async (Guid id, FixedAssetService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } a ? Results.Ok(a) : Results.NotFound()).RequirePermission(AssetPermissions.View);
        app.MapPut("/api/v1/assets/{id:guid}", async (Guid id, SaveAssetRequest r, FixedAssetService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(AssetPermissions.Manage);
        app.MapPost("/api/v1/assets/{id:guid}/acquire", async (Guid id, AcquireAssetRequest r, FixedAssetService s, CancellationToken ct) =>
            Results.Ok(await s.AcquireAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(AssetPermissions.Manage);
        app.MapPost("/api/v1/assets/{id:guid}/events", async (Guid id, AssetEventRequest r, FixedAssetService s, CancellationToken ct) =>
            Results.Ok(await s.AddEventAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(AssetPermissions.Manage);
        app.MapPost("/api/v1/assets/{id:guid}/dispose", async (Guid id, DisposeAssetRequest r, FixedAssetService s, CancellationToken ct) =>
            Results.Ok(await s.DisposeAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(AssetPermissions.Manage);
        // Cash-flow forecast (treasury module, computed from the documents this module can see).
        app.MapGet(CashForecastApi.Forecast, async (int? weeks, CashForecastService s, CancellationToken ct) =>
            Results.Ok(await s.ForecastAsync(weeks ?? 8, ct).ConfigureAwait(false))).RequirePermission("treasury.view");
        return app;
    }
}
