using ErpPos.Identity.Api;
using ErpPos.Platform.Data;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Api;

/// <summary>Restaurant POS routes: tables setup, floor, send to production, table actions, production screen, bill and payment.</summary>
public static class RestaurantEndpoints
{
    public static IEndpointRouteBuilder MapRestaurantEndpoints(this IEndpointRouteBuilder app)
    {
        // ---- setup ----
        app.MapGet(RestaurantApi.Areas, async (Guid? branchId, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.AreasAsync(branchId, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Sell);
        app.MapPost(RestaurantApi.Areas, async (SaveDiningAreaRequest r, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAreaAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Setup);
        app.MapPut(RestaurantApi.Areas + "/{id:guid}", async (Guid id, SaveDiningAreaRequest r, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAreaAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Setup);
        app.MapGet(RestaurantApi.Tables, async (Guid? branchId, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.TablesAsync(branchId, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Sell);
        app.MapPost(RestaurantApi.Tables, async (SaveDiningTableRequest r, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.SaveTableAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Setup);
        app.MapPut(RestaurantApi.Tables + "/{id:guid}", async (Guid id, SaveDiningTableRequest r, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.SaveTableAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Setup);

        // ---- floor and orders ----
        app.MapGet(RestaurantApi.Floor, async (Guid? branchId, RestaurantService s, ErpPosDbContext db, CancellationToken ct) =>
            await s.FloorAsync(branchId, SalesEndpoints.Names(db), ct).ConfigureAwait(false) is { } f ? Results.Ok(f) : Results.NotFound())
            .RequirePermission(SalesPermissions.Sell);
        app.MapGet("/api/v1/restaurant/orders/{id:guid}", async (Guid id, RestaurantService s, ErpPosDbContext db, CancellationToken ct) =>
            await s.OrderAsync(id, SalesEndpoints.Names(db), ct).ConfigureAwait(false) is { } o ? Results.Ok(o) : Results.NotFound())
            .RequirePermission(SalesPermissions.Sell);
        app.MapPost(RestaurantApi.Send, async (SendOrderRequest r, HttpContext http, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.SendAsync(r, SalesEndpoints.Authorizer(http), ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Sell);
        app.MapPut("/api/v1/restaurant/orders/{id:guid}", async (Guid id, UpdateOrderRequest r, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.UpdateAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Sell);

        // Table actions (logged through the audit of the changed rows).
        app.MapPost("/api/v1/restaurant/orders/{id:guid}/move", async (Guid id, MoveOrderRequest r, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.MoveAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(RestaurantPermissions.TableTransfer);
        app.MapPost("/api/v1/restaurant/orders/{id:guid}/merge", async (Guid id, MergeOrderRequest r, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.MergeAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(RestaurantPermissions.TableTransfer);
        app.MapPost("/api/v1/restaurant/orders/{id:guid}/split", async (Guid id, SplitOrderRequest r, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.SplitAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(RestaurantPermissions.TableTransfer);

        // Voids: sensitive actions ("with approval" users send a manager approval).
        app.MapPost("/api/v1/restaurant/orders/{id:guid}/cancel", async (Guid id, CancelOrderRequest r, HttpContext http, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.CancelAsync(id, r, SalesEndpoints.ApprovalOf(http), ct).ConfigureAwait(false))).RequireAction(SalesPermissions.Void);
        app.MapPost("/api/v1/restaurant/lines/{id:guid}/void", async (Guid id, VoidLineRequest r, HttpContext http, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.VoidLineAsync(id, r, SalesEndpoints.ApprovalOf(http), ct).ConfigureAwait(false))).RequireAction(RestaurantPermissions.LineVoid);
        app.MapPost("/api/v1/restaurant/lines/{id:guid}/status", async (Guid id, LineStatusRequest r, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.SetLineStatusAsync(id, r, ct).ConfigureAwait(false))).RequireAnyPermission(SalesPermissions.Sell, RestaurantPermissions.ProductionScreen);

        app.MapPost("/api/v1/restaurant/orders/{id:guid}/pay", async (Guid id, PayOrderRequest r, HttpContext http, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.PayAsync(id, r, SalesEndpoints.Authorizer(http), ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Sell);

        app.MapGet(RestaurantApi.Production, async (int? zone, RestaurantService s, ErpPosDbContext db, CancellationToken ct) =>
            Results.Ok(await s.ProductionAsync(zone ?? 0, SalesEndpoints.Names(db), ct).ConfigureAwait(false)))
            .RequireAnyPermission(RestaurantPermissions.ProductionScreen, SalesPermissions.Sell);

        // ---- kitchen ingredient substitute ----
        app.MapGet("/api/v1/restaurant/lines/{id:guid}/ingredients", async (Guid id, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.LineIngredientsAsync(id, ct).ConfigureAwait(false))).RequireAnyPermission(RestaurantPermissions.ProductionScreen, SalesPermissions.Sell);
        app.MapPost("/api/v1/restaurant/lines/{id:guid}/substitute", async (Guid id, SubstituteRequest r, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.SubstituteAsync(id, r, ct).ConfigureAwait(false))).RequireAnyPermission(RestaurantPermissions.ProductionScreen, SalesPermissions.Sell);

        // ---- reports (erp-saas Restaurant Reports): managers who close shifts or days ----
        app.MapGet("/api/v1/restaurant/reports/{kind}", async (string kind, DateOnly? from, DateOnly? to, Guid? branchId, RestaurantReportService s, ErpPosDbContext db,
            CancellationToken ct) =>
        {
            var end = to ?? DateOnly.FromDateTime(DateTime.UtcNow);
            return RestaurantReports.All.Contains(kind)
                ? Results.Ok(await s.ReportAsync(kind, from ?? new DateOnly(end.Year, end.Month, 1), end, branchId, SalesEndpoints.Names(db), ct).ConfigureAwait(false))
                : Results.NotFound();
        }).RequireAnyPermission(SalesPermissions.ShiftClose, SalesPermissions.DayClose);

        // ---- prints ----
        app.MapGet("/api/v1/restaurant/orders/{id:guid}/ticket", async (Guid id, int round, int zone, RestaurantService s, RestaurantPrints prints, ErpPosDbContext db,
            CancellationToken ct) =>
        {
            var order = await s.OrderAsync(id, SalesEndpoints.Names(db), ct).ConfigureAwait(false);
            var doc = order is null ? null : await prints.TicketAsync(id, round, zone, order.Summary.Waiter, ct).ConfigureAwait(false);
            return doc is null ? Results.NotFound() : Results.Ok(SalesEndpoints.Rendered($"ticket-{order!.Summary.Number}-{round}.pdf", doc));
        }).RequirePermission(SalesPermissions.Sell);
        app.MapGet("/api/v1/restaurant/lines/{id:guid}/void-ticket", async (Guid id, RestaurantPrints prints, ErpPosDbContext db, CancellationToken ct) =>
        {
            var line = await db.Set<ErpPos.Sales.Domain.TableOrderLine>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct).ConfigureAwait(false);
            var waiter = line?.VoidedBy is { } by ? (await SalesEndpoints.Names(db)([by], ct).ConfigureAwait(false)).GetValueOrDefault(by) : null;
            var doc = await prints.VoidTicketAsync(id, waiter, ct).ConfigureAwait(false);
            return doc is null ? Results.NotFound() : Results.Ok(SalesEndpoints.Rendered($"void-{id:N}.pdf", doc));
        }).RequirePermission(SalesPermissions.Sell);
        app.MapPut(RestaurantApi.Layout, async (SaveTableLayoutRequest r, RestaurantService s, CancellationToken ct) =>
            Results.Ok(await s.SaveLayoutAsync(r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Setup);
        app.MapGet("/api/v1/restaurant/orders/{id:guid}/bill", async (Guid id, RestaurantService s, RestaurantPrints prints, ErpPosDbContext db, CancellationToken ct) =>
        {
            var order = await s.OrderAsync(id, SalesEndpoints.Names(db), ct).ConfigureAwait(false);
            var doc = order is null ? null : await prints.BillAsync(id, order.Summary.Waiter, ct).ConfigureAwait(false);
            return doc is null ? Results.NotFound() : Results.Ok(SalesEndpoints.Rendered($"bill-{order!.Summary.Number}.pdf", doc));
        }).RequirePermission(SalesPermissions.Sell);
        return app;
    }
}
