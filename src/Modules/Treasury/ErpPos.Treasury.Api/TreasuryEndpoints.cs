using ErpPos.Identity.Api;
using ErpPos.Treasury.Contracts;
using ErpPos.Treasury.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Treasury.Api;

/// <summary>Treasury core (Phase 2): accounts, receipts, payments, transfers, statements. Till shifts are under the POS routes.</summary>
public static class TreasuryEndpoints
{
    public static IEndpointRouteBuilder MapTreasuryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(TreasuryApi.Accounts, async (bool? includeInactive, TreasuryService s, CancellationToken ct) =>
            Results.Ok(await s.AccountsAsync(includeInactive ?? false, ct).ConfigureAwait(false))).RequireAnyPermission(TreasuryPermissions.View, "pos.cash.movement");
        app.MapPost(TreasuryApi.Accounts, async (SaveMoneyAccountRequest r, TreasuryService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAccountAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.Manage);
        app.MapPut(TreasuryApi.Accounts + "/{id:guid}", async (Guid id, SaveMoneyAccountRequest r, TreasuryService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAccountAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.Manage);

        app.MapGet("/api/v1/treasury/accounts/{id:guid}/statement", async (Guid id, DateOnly? from, DateOnly? to, TreasuryService s, CancellationToken ct) =>
        {
            var end = to ?? DateOnly.FromDateTime(DateTime.UtcNow);
            return await s.StatementAsync(id, from ?? end.AddDays(-30), end, ct).ConfigureAwait(false) is { } st ? Results.Ok(st) : Results.NotFound();
        }).RequirePermission(TreasuryPermissions.View);

        app.MapGet(TreasuryApi.Movements, async (DateOnly? from, DateOnly? to, Guid? accountId, TreasuryService s, CancellationToken ct) =>
        {
            var end = to ?? DateOnly.FromDateTime(DateTime.UtcNow);
            return Results.Ok(await s.MovementsAsync(from ?? end.AddDays(-7), end, accountId, ct).ConfigureAwait(false));
        }).RequirePermission(TreasuryPermissions.View);

        app.MapPost(TreasuryApi.Receipts, async (CreateMoneyEntryRequest r, TreasuryService s, CancellationToken ct) =>
            Results.Ok(await s.EntryAsync(true, r, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.Manage);
        app.MapPost(TreasuryApi.Payments, async (CreateMoneyEntryRequest r, TreasuryService s, CancellationToken ct) =>
            Results.Ok(await s.EntryAsync(false, r, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.Manage);
        app.MapPost(TreasuryApi.Transfers, async (CreateTransferRequest r, TreasuryService s, CancellationToken ct) =>
            Results.Ok(await s.TransferAsync(r, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.Manage);
        return app;
    }
}
