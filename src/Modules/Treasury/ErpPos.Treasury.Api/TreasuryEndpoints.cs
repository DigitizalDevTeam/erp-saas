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
    private static Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IReadOnlyDictionary<Guid, string>>> Names(ErpPos.Platform.Data.ErpPosDbContext db) =>
        async (ids, ct) => await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToDictionaryAsync(
            System.Linq.Queryable.Where(Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.Set<ErpPos.Identity.Domain.User>()), u => ids.Contains(u.Id)),
            u => u.Id, u => u.DisplayName, ct).ConfigureAwait(false);

    /// <summary>Payment requests (approval), payment batches and staff advances (PHASE-06 module 15).</summary>
    public static IEndpointRouteBuilder MapPaymentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(PaymentsApi.Requests, async (int? status, PaymentsService s, ErpPos.Platform.Data.ErpPosDbContext db, CancellationToken ct) =>
            Results.Ok(await s.RequestsAsync(status, Names(db), ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.View);
        app.MapPost(PaymentsApi.Requests, async (SavePaymentRequestRequest r, PaymentsService s, CancellationToken ct) =>
            Results.Ok(await s.SaveRequestAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.View);
        app.MapPut("/api/v1/treasury/requests/{id:guid}", async (Guid id, SavePaymentRequestRequest r, PaymentsService s, CancellationToken ct) =>
            Results.Ok(await s.SaveRequestAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.View);
        app.MapPost("/api/v1/treasury/requests/{id:guid}/submit", async (Guid id, PaymentsService s, CancellationToken ct) =>
            Results.Ok(await s.SubmitAsync(id, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.View);
        app.MapPost("/api/v1/treasury/requests/{id:guid}/cancel", async (Guid id, PaymentsService s, CancellationToken ct) =>
            Results.Ok(await s.CancelRequestAsync(id, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.View);
        app.MapPost("/api/v1/treasury/requests/{id:guid}/decide", async (Guid id, DecisionRequest r, PaymentsService s, CancellationToken ct) =>
            Results.Ok(await s.DecideAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.Approve);
        app.MapPost("/api/v1/treasury/requests/{id:guid}/pay", async (Guid id, PayRequestRequest r, PaymentsService s, CancellationToken ct) =>
            Results.Ok(await s.PayRequestAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.Manage);

        app.MapGet(PaymentsApi.Batches, async (PaymentsService s, ErpPos.Platform.Data.ErpPosDbContext db, CancellationToken ct) =>
            Results.Ok(await s.BatchesAsync(Names(db), ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.View);
        app.MapPost(PaymentsApi.Batches, async (CreateBatchRequest r, PaymentsService s, CancellationToken ct) =>
            Results.Ok(await s.CreateBatchAsync(r, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.Manage);
        app.MapPost("/api/v1/treasury/batches/{id:guid}/approve", async (Guid id, PaymentsService s, CancellationToken ct) =>
            Results.Ok(await s.ApproveBatchAsync(id, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.Approve);
        app.MapPost("/api/v1/treasury/batches/{id:guid}/pay", async (Guid id, PaymentsService s, CancellationToken ct) =>
            Results.Ok(await s.PayBatchAsync(id, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.Manage);
        app.MapPost("/api/v1/treasury/batches/{id:guid}/cancel", async (Guid id, PaymentsService s, CancellationToken ct) =>
            Results.Ok(await s.CancelBatchAsync(id, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.Manage);

        // Vouchers #63–65 (receipt, payment, transfer) for one treasury movement.
        app.MapGet("/api/v1/treasury/movements/{id:guid}/voucher", async (Guid id, TreasuryPrints p, CancellationToken ct) =>
            await p.VoucherAsync(id, ct).ConfigureAwait(false) is { } doc
                ? Results.Ok(new ErpPos.Settings.Contracts.RenderedDocumentDto($"voucher-{id:N}.pdf", Convert.ToBase64String(doc.Pdf),
                    doc.Pages.Select(Convert.ToBase64String).ToList(), doc.RasterDpi))
                : Results.NotFound()).RequirePermission(TreasuryPermissions.View);

        app.MapGet(PaymentsApi.Advances, async (bool? open, PaymentsService s, CancellationToken ct) =>
            Results.Ok(await s.AdvancesAsync(open ?? false, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.View);
        app.MapPost(PaymentsApi.Advances, async (CreateAdvanceRequest r, PaymentsService s, CancellationToken ct) =>
            Results.Ok(await s.CreateAdvanceAsync(r, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.Manage);
        app.MapPost("/api/v1/treasury/advances/{id:guid}/settle", async (Guid id, SettleAdvanceRequest r, PaymentsService s, CancellationToken ct) =>
            Results.Ok(await s.SettleAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(TreasuryPermissions.Manage);
        return app;
    }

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
