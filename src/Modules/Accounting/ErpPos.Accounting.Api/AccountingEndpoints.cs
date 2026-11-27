using System.Globalization;
using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Infrastructure;
using ErpPos.Identity.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Accounting.Api;

/// <summary>Accounting core (Phase 2 part 4): chart, mapping, journals, trial balance, ledger. Names follow the PC's language.</summary>
public static class AccountingEndpoints
{
    private static string Lang => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    public static IEndpointRouteBuilder MapAccountingEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(AccountingApi.Accounts, async (AccountingService s, CancellationToken ct) =>
            Results.Ok(await s.AccountsAsync(Lang, ct).ConfigureAwait(false))).RequireAnyPermission(AccountingPermissions.View, AccountingPermissions.Manage);
        app.MapPost(AccountingApi.Accounts, async (SaveLedgerAccountRequest r, AccountingService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAccountAsync(null, r, Lang, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Manage);
        app.MapPut(AccountingApi.Accounts + "/{id:guid}", async (Guid id, SaveLedgerAccountRequest r, AccountingService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAccountAsync(id, r, Lang, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Manage);

        app.MapGet(AccountingApi.Mapping, async (AccountingService s, CancellationToken ct) =>
            Results.Ok(await s.MappingAsync(Lang, ct).ConfigureAwait(false))).RequireAnyPermission(AccountingPermissions.View, AccountingPermissions.Manage);
        app.MapPut(AccountingApi.Mapping, async (SaveMappingRequest r, AccountingService s, CancellationToken ct) =>
            Results.Ok(await s.SaveMappingAsync(r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Manage);
        app.MapGet(AccountingApi.MappingCheck, async (AccountingService s, CancellationToken ct) =>
            Results.Ok(await s.CheckAsync(Lang, ct).ConfigureAwait(false))).RequireAnyPermission(AccountingPermissions.View, AccountingPermissions.Manage);

        app.MapGet(AccountingApi.Journals, async (DateOnly? from, DateOnly? to, string? sourceType, Guid? accountId, AccountingService s, CancellationToken ct) =>
        {
            var end = to ?? Today;
            return Results.Ok(await s.JournalsAsync(from ?? end.AddDays(-30), end, sourceType, accountId, ct).ConfigureAwait(false));
        }).RequirePermission(AccountingPermissions.View);
        app.MapGet("/api/v1/accounting/journals/{id:guid}", async (Guid id, AccountingService s, CancellationToken ct) =>
            await s.JournalAsync(id, Lang, ct).ConfigureAwait(false) is { } j ? Results.Ok(j) : Results.NotFound()).RequirePermission(AccountingPermissions.View);
        app.MapPost(AccountingApi.Journals, async (CreateJournalRequest r, AccountingService s, CancellationToken ct) =>
            Results.Ok(await s.CreateJournalAsync(r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Journal);
        app.MapPost("/api/v1/accounting/journals/{id:guid}/reverse", async (Guid id, ReverseJournalRequest r, AccountingService s, CancellationToken ct) =>
            Results.Ok(await s.ReverseAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Journal);

        app.MapGet(AccountingApi.TrialBalance, async (DateOnly? from, DateOnly? to, Guid? branchId, AccountingService s, CancellationToken ct) =>
        {
            var end = to ?? Today;
            return Results.Ok(await s.TrialBalanceAsync(from ?? new DateOnly(end.Year, 1, 1), end, branchId, Lang, ct).ConfigureAwait(false));
        }).RequirePermission(AccountingPermissions.View);
        app.MapGet(AccountingApi.Ledger, async (Guid accountId, DateOnly? from, DateOnly? to, Guid? branchId, AccountingService s, CancellationToken ct) =>
        {
            var end = to ?? Today;
            return await s.LedgerAsync(accountId, from ?? new DateOnly(end.Year, 1, 1), end, branchId, Lang, ct).ConfigureAwait(false) is { } l
                ? Results.Ok(l) : Results.NotFound();
        }).RequirePermission(AccountingPermissions.View);
        return app;
    }
}
