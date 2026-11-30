using ErpPos.Identity.Api;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Inventory.Api;

/// <summary>Kitchen production (Phase 5 module 12): production orders, plans by expected guests, report, order sheet.</summary>
public static class ProductionEndpoints
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    public static IEndpointRouteBuilder MapProductionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(ProductionApi.Orders, async (DateOnly? from, DateOnly? to, int? status, ProductionService s, CancellationToken ct) =>
        {
            var end = to ?? Today.AddDays(7);
            return Results.Ok(await s.ListAsync(from ?? Today.AddDays(-14), end, status, ct).ConfigureAwait(false));
        }).RequireAnyPermission(ProductionPermissions.Manage, "production.screen");
        app.MapGet("/api/v1/kitchen/production/{id:guid}", async (Guid id, ProductionService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } o ? Results.Ok(o) : Results.NotFound()).RequireAnyPermission(ProductionPermissions.Manage, "production.screen");
        app.MapPost(ProductionApi.Orders, async (CreateProductionOrderRequest r, ProductionService s, CancellationToken ct) =>
            Results.Ok(await s.CreateAsync(r, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);
        app.MapPost("/api/v1/kitchen/production/{id:guid}/start", async (Guid id, ProductionService s, CancellationToken ct) =>
            Results.Ok(await s.StartAsync(id, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);
        app.MapPost("/api/v1/kitchen/production/{id:guid}/complete", async (Guid id, CompleteProductionRequest r, ProductionService s, CancellationToken ct) =>
            Results.Ok(await s.CompleteAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);
        app.MapPost("/api/v1/kitchen/production/{id:guid}/cancel", async (Guid id, ProductionService s, CancellationToken ct) =>
            Results.Ok(await s.CancelAsync(id, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);
        app.MapGet("/api/v1/kitchen/production/{id:guid}/sheet", async (Guid id, ProductionService s, CancellationToken ct) =>
            await s.SheetAsync(id, ct).ConfigureAwait(false) is { } doc
                ? Results.Ok(new ErpPos.Settings.Contracts.RenderedDocumentDto($"production-{id:N}.pdf", Convert.ToBase64String(doc.Pdf),
                    doc.Pages.Select(Convert.ToBase64String).ToList(), doc.RasterDpi))
                : Results.NotFound()).RequireAnyPermission(ProductionPermissions.Manage, "production.screen");

        app.MapGet(ProductionApi.Plans, async (DateOnly? date, Guid warehouseId, ProductionService s, CancellationToken ct) =>
            await s.PlanAsync(date ?? Today, warehouseId, ct).ConfigureAwait(false) is { } p ? Results.Ok(p) : Results.NoContent())
            .RequirePermission(ProductionPermissions.Manage);
        app.MapPut(ProductionApi.Plans, async (SaveProductionPlanRequest r, ProductionService s, CancellationToken ct) =>
            Results.Ok(await s.SavePlanAsync(r, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);
        app.MapPost("/api/v1/kitchen/plans/{id:guid}/orders", async (Guid id, ProductionService s, CancellationToken ct) =>
            Results.Ok(await s.CreateOrdersAsync(id, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);
        app.MapGet(ProductionApi.Report, async (DateOnly? from, DateOnly? to, ProductionService s, CancellationToken ct) =>
            Results.Ok(await s.ReportAsync(from ?? new DateOnly(Today.Year, Today.Month, 1), to ?? Today, ct).ConfigureAwait(false)))
            .RequirePermission(ProductionPermissions.Manage);
        app.MapGet(DailySpecialApi.Specials, async (DateOnly? from, DateOnly? to, DailySpecialService s, CancellationToken ct) =>
        {
            var start = from ?? DateOnly.FromDateTime(DateTime.Now); // the shop's day, like the POS
            return Results.Ok(await s.ListAsync(start, to ?? start.AddDays(6), ct).ConfigureAwait(false));
        }).RequireAnyPermission(ProductionPermissions.Manage, "production.screen");
        app.MapPost(DailySpecialApi.Specials, async (CreateSpecialRequest r, DailySpecialService s, CancellationToken ct) =>
            Results.Ok(await s.CreateFromDishAsync(r, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);
        app.MapPost(DailySpecialApi.OnTheSpot, async (CreateOnTheSpotRequest r, DailySpecialService s, CancellationToken ct) =>
            Results.Ok(await s.CreateOnTheSpotAsync(r, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);
        app.MapPost("/api/v1/kitchen/specials/{id:guid}/cancel", async (Guid id, DailySpecialService s, CancellationToken ct) =>
            Results.Ok(await s.CancelAsync(id, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);

        app.MapGet(BuffetApi.Events, async (DateOnly? from, DateOnly? to, BuffetService s, CancellationToken ct) =>
        {
            var end = to ?? DateOnly.FromDateTime(DateTime.Now).AddDays(14);
            return Results.Ok(await s.ListAsync(from ?? end.AddDays(-45), end, ct).ConfigureAwait(false));
        }).RequirePermission(ProductionPermissions.Manage);
        app.MapGet("/api/v1/kitchen/buffets/{id:guid}", async (Guid id, BuffetService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } b ? Results.Ok(b) : Results.NotFound()).RequirePermission(ProductionPermissions.Manage);
        app.MapPost(BuffetApi.Events, async (SaveBuffetRequest r, BuffetService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);
        app.MapPut("/api/v1/kitchen/buffets/{id:guid}", async (Guid id, SaveBuffetRequest r, BuffetService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);
        app.MapPost("/api/v1/kitchen/buffets/{id:guid}/prepare", async (Guid id, BuffetService s, CancellationToken ct) =>
            Results.Ok(await s.PrepareAsync(id, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);
        app.MapPost("/api/v1/kitchen/buffets/{id:guid}/close", async (Guid id, CloseBuffetRequest r, BuffetService s, CancellationToken ct) =>
            Results.Ok(await s.CloseAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);
        app.MapPost("/api/v1/kitchen/buffets/{id:guid}/cancel", async (Guid id, BuffetService s, CancellationToken ct) =>
            Results.Ok(await s.CancelAsync(id, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);

        app.MapGet(CostControlApi.Dishes, async (string? search, bool? alertsOnly, CostControlService s, CancellationToken ct) =>
            Results.Ok(await s.DishesAsync(search, alertsOnly ?? false, ct).ConfigureAwait(false))).RequirePermission(ProductionPermissions.Manage);
        return app;
    }
}
