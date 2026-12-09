using System.Security.Claims;
using ErpPos.Identity.Api;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Inventory.Api;

/// <summary>Transfers and stock counts. Sending needs "transfer" on the source, receiving "receive" on the destination.</summary>
public static class TransferEndpoints
{
    public static IEndpointRouteBuilder MapTransferEndpoints(this IEndpointRouteBuilder app)
    {
        // ---- transfers ----
        app.MapGet(TransferApi.Transfers, async (HttpContext http, InventorySetupService setup, TransferService s, CancellationToken ct) =>
        {
            var a = await AccessAsync(http, setup, ct).ConfigureAwait(false);
            return Results.Ok(await s.ListAsync(a.All, a.Receive, ct).ConfigureAwait(false));
        }).RequirePermission(StockPermissions.View);

        app.MapGet(TransferApi.Transfers + "/{id:guid}", async (Guid id, HttpContext http, InventorySetupService setup, TransferService s, CancellationToken ct) =>
        {
            var a = await AccessAsync(http, setup, ct).ConfigureAwait(false);
            return await s.GetAsync(id, a.Receive, ct).ConfigureAwait(false) is { } t && Sees(a, t) ? Results.Ok(t) : Results.NotFound();
        }).RequirePermission(StockPermissions.View);

        app.MapPost(TransferApi.Transfers, async (CreateTransferRequest r, HttpContext http, InventorySetupService setup, TransferService s, CancellationToken ct) =>
        {
            var a = await AccessAsync(http, setup, ct).ConfigureAwait(false);
            if (!a.Transfer.Contains(r.FromWarehouseId) || (r.ReceiveNow && !a.Receive.Contains(r.ToWarehouseId)))
            {
                return Results.Ok(InventoryResult.Fail("document.no_access", "You may not move stock between these warehouses."));
            }

            return Results.Ok(await s.CreateAsync(r, ct).ConfigureAwait(false));
        }).RequirePermission(TransferPermissions.Transfer);

        app.MapPost(TransferApi.Transfers + "/{id:guid}/send", async (Guid id, HttpContext http, InventorySetupService setup, TransferService s, CancellationToken ct) =>
        {
            var a = await AccessAsync(http, setup, ct).ConfigureAwait(false);
            var t = await s.GetAsync(id, a.Receive, ct).ConfigureAwait(false);
            return t is null ? Results.NotFound()
                : !a.Transfer.Contains(t.Summary.FromWarehouseId) ? Results.Ok(InventoryResult.Fail("document.no_access", "You may not send from this warehouse."))
                : Results.Ok(await s.SendAsync(id, ct).ConfigureAwait(false));
        }).RequirePermission(TransferPermissions.Transfer);

        app.MapPost(TransferApi.Transfers + "/{id:guid}/receive", async (Guid id, ReceiveTransferRequest r, HttpContext http, InventorySetupService setup, TransferService s, CancellationToken ct) =>
        {
            var a = await AccessAsync(http, setup, ct).ConfigureAwait(false);
            var t = await s.GetAsync(id, a.Receive, ct).ConfigureAwait(false);
            return t is null ? Results.NotFound()
                : !t.Summary.CanReceive && t.Summary.Status == 1 ? Results.Ok(InventoryResult.Fail("document.no_access", "You may not receive into this warehouse."))
                : Results.Ok(await s.ReceiveAsync(id, r, ct).ConfigureAwait(false));
        }).RequirePermission(StockPermissions.View);

        app.MapPost(TransferApi.Transfers + "/{id:guid}/cancel", async (Guid id, HttpContext http, InventorySetupService setup, TransferService s, CancellationToken ct) =>
        {
            var a = await AccessAsync(http, setup, ct).ConfigureAwait(false);
            var t = await s.GetAsync(id, a.Receive, ct).ConfigureAwait(false);
            return t is null || !Sees(a, t) ? Results.NotFound()
                : !a.Transfer.Contains(t.Summary.FromWarehouseId) ? Results.Ok(InventoryResult.Fail("document.no_access", "You may not cancel transfers from this warehouse."))
                : Results.Ok(await s.CancelAsync(id, ct).ConfigureAwait(false));
        }).RequirePermission(TransferPermissions.Transfer);

        // ---- counts ----
        app.MapGet(TransferApi.Counts, async (HttpContext http, InventorySetupService setup, CountService s, CancellationToken ct) =>
            Results.Ok(await s.ListAsync((await AccessAsync(http, setup, ct).ConfigureAwait(false)).All, ct).ConfigureAwait(false)))
            .RequirePermission(StockPermissions.View);
        app.MapGet(TransferApi.Counts + "/{id:guid}", async (Guid id, HttpContext http, InventorySetupService setup, CountService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } c && await SeesCountAsync(http, setup, c, ct).ConfigureAwait(false) ? Results.Ok(c) : Results.NotFound()).RequirePermission(TransferPermissions.Count);
        app.MapPost(TransferApi.Counts, async (StartCountRequest r, HttpContext http, InventorySetupService setup, CountService s, CancellationToken ct) =>
            !(await AccessAsync(http, setup, ct).ConfigureAwait(false)).All.Contains(r.WarehouseId)
                ? Results.Ok(InventoryResult.Fail("document.no_access", "You don't work with this warehouse."))
                : Results.Ok(await s.StartAsync(r, ct).ConfigureAwait(false))).RequirePermission(TransferPermissions.Count);
        app.MapPut(TransferApi.Counts + "/{id:guid}/lines", async (Guid id, SaveCountRequest r, HttpContext http, InventorySetupService setup, CountService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } c && await SeesCountAsync(http, setup, c, ct).ConfigureAwait(false)
                ? Results.Ok(await s.SaveAsync(id, r, ct).ConfigureAwait(false)) : Results.NotFound()).RequirePermission(TransferPermissions.Count);
        app.MapPost(TransferApi.Counts + "/{id:guid}/post", async (Guid id, HttpContext http, InventorySetupService setup, CountService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } c && await SeesCountAsync(http, setup, c, ct).ConfigureAwait(false)
                ? Results.Ok(await s.PostAsync(id, ct).ConfigureAwait(false)) : Results.NotFound()).RequireAction(StockPermissions.Adjust);
        app.MapPost(TransferApi.Counts + "/{id:guid}/cancel", async (Guid id, HttpContext http, InventorySetupService setup, CountService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } c && await SeesCountAsync(http, setup, c, ct).ConfigureAwait(false)
                ? Results.Ok(await s.CancelAsync(id, ct).ConfigureAwait(false)) : Results.NotFound()).RequirePermission(TransferPermissions.Count);

        return app;
    }

    private static bool Sees(Access a, TransferDto t) => a.All.Contains(t.Summary.FromWarehouseId) || a.All.Contains(t.Summary.ToWarehouseId);

    private static async Task<bool> SeesCountAsync(HttpContext http, InventorySetupService setup, CountDto c, CancellationToken ct) =>
        (await AccessAsync(http, setup, ct).ConfigureAwait(false)).All.Contains(c.Summary.WarehouseId);

    private sealed record Access(IReadOnlyCollection<Guid> All, IReadOnlyCollection<Guid> Receive, IReadOnlyCollection<Guid> Transfer);

    private static async Task<Access> AccessAsync(HttpContext http, InventorySetupService setup, CancellationToken ct)
    {
        if (PermissionEndpoints.CurrentUserId(http) is not { } user)
        {
            return new Access([], [], []);
        }

        var isAdmin = http.User.HasClaim(ClaimTypes.Role, "admin");
        var mine = await setup.WarehousesForUserAsync(user, isAdmin, ct).ConfigureAwait(false);
        return new Access(
            mine.Select(w => w.WarehouseId).ToList(),
            mine.Where(w => isAdmin || w.CanReceive).Select(w => w.WarehouseId).ToList(),
            mine.Where(w => isAdmin || w.CanTransfer).Select(w => w.WarehouseId).ToList());
    }
}
