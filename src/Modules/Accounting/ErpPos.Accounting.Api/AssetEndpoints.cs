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
        // ---- prints: #67 register, #68 schedule, #66 asset tags ----
        static IResult Pdf(ErpPos.Platform.Documents.RenderedDocument? doc, string name) => doc is null
            ? Results.NotFound()
            : Results.Ok(new ErpPos.Settings.Contracts.RenderedDocumentDto(name, Convert.ToBase64String(doc.Pdf), doc.Pages.Select(Convert.ToBase64String).ToList(), doc.RasterDpi));
        app.MapPost(AssetApi.Import, async (ImportAssetsRequest r, FixedAssetService s, CancellationToken ct) =>
            Results.Ok(await s.ImportAsync(r, ct).ConfigureAwait(false))).RequirePermission(AssetPermissions.Manage);
        app.MapGet(AssetApi.Register, async (DateOnly? asOf, AssetPrints p, CancellationToken ct) =>
            Pdf(await p.RegisterAsync(asOf ?? DateOnly.FromDateTime(DateTime.Today), ct).ConfigureAwait(false), "asset-register.pdf")).RequirePermission(AssetPermissions.View);
        app.MapGet("/api/v1/assets/{id:guid}/schedule", async (Guid id, AssetPrints p, CancellationToken ct) =>
            Pdf(await p.ScheduleAsync(id, ct).ConfigureAwait(false), $"asset-{id:N}.pdf")).RequirePermission(AssetPermissions.View);
        app.MapGet("/api/v1/assets/{id:guid}/tag", async (Guid id, AssetPrints p, CancellationToken ct) =>
            Pdf(await p.TagsAsync([id], ct).ConfigureAwait(false), $"asset-tag-{id:N}.pdf")).RequirePermission(AssetPermissions.View);

        // ---- cost centres (PHASE-06 module 14) ----
        app.MapGet(CostCentreApi.Centres, async (CostCentreService s, CancellationToken ct) => Results.Ok(await s.CentresAsync(ct).ConfigureAwait(false)))
            .RequirePermission(AccountingPermissions.View);
        app.MapPost(CostCentreApi.Centres, async (SaveCostCentreRequest r, CostCentreService s, CancellationToken ct) =>
            Results.Ok(await s.SaveCentreAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Manage);
        app.MapPut("/api/v1/costcentres/{id:guid}", async (Guid id, SaveCostCentreRequest r, CostCentreService s, CancellationToken ct) =>
            Results.Ok(await s.SaveCentreAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Manage);
        app.MapGet("/api/v1/costcentres/{id:guid}/budget", async (Guid id, int? year, CostCentreService s, CancellationToken ct) =>
            await s.BudgetAsync(id, year ?? DateTime.Today.Year, ct).ConfigureAwait(false) is { } b ? Results.Ok(b) : Results.NotFound())
            .RequirePermission(AccountingPermissions.View);
        app.MapPut("/api/v1/costcentres/{id:guid}/budget", async (Guid id, SaveCostBudgetRequest r, CostCentreService s, CancellationToken ct) =>
            Results.Ok(await s.SaveBudgetAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Manage);
        app.MapPost("/api/v1/costcentres/{id:guid}/budget/submit", async (Guid id, int year, CostCentreService s, CancellationToken ct) =>
            Results.Ok(await s.SubmitBudgetAsync(id, year, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Manage);
        app.MapPost("/api/v1/costcentres/{id:guid}/budget/decide", async (Guid id, CostBudgetDecisionRequest r, CostCentreService s, CancellationToken ct) =>
            Results.Ok(await s.DecideBudgetAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(CostCentrePermissions.ApproveBudget);
        app.MapGet(CostCentreApi.Templates, async (CostCentreService s, CancellationToken ct) => Results.Ok(await s.TemplatesAsync(ct).ConfigureAwait(false)))
            .RequirePermission(AccountingPermissions.View);
        app.MapPost(CostCentreApi.Templates, async (SaveAllocationTemplateRequest r, CostCentreService s, CancellationToken ct) =>
            Results.Ok(await s.SaveTemplateAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Manage);
        app.MapPut("/api/v1/costcentres/allocations/{id:guid}", async (Guid id, SaveAllocationTemplateRequest r, CostCentreService s, CancellationToken ct) =>
            Results.Ok(await s.SaveTemplateAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Manage);
        app.MapPost("/api/v1/costcentres/allocations/{id:guid}/run", async (Guid id, RunAllocationRequest r, CostCentreService s, CancellationToken ct) =>
            Results.Ok(await s.RunAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Journal);
        app.MapGet(CostCentreApi.Report, async (DateOnly? from, DateOnly? to, CostCentreService s, CancellationToken ct) =>
        {
            var end = to ?? DateOnly.FromDateTime(DateTime.Today);
            return Results.Ok(await s.ReportAsync(from ?? new DateOnly(end.Year, 1, 1), end, ct).ConfigureAwait(false));
        }).RequirePermission(AccountingPermissions.View);

        // Cash-flow forecast (treasury module, computed from the documents this module can see).
        app.MapGet(CashForecastApi.Forecast, async (int? weeks, CashForecastService s, CancellationToken ct) =>
            Results.Ok(await s.ForecastAsync(weeks ?? 8, ct).ConfigureAwait(false))).RequirePermission("treasury.view");
        return app;
    }
}
