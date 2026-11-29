using System.Globalization;
using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Infrastructure;
using ErpPos.Identity.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Accounting.Api;

/// <summary>Accounting core (Phase 2 part 4): chart, mapping, journals, trial balance, ledger. Names follow the PC's language.</summary>
public static class AccountingEndpoints
{
    private static string Lang => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>The user may post into soft-locked periods (accounting.period_override at the direct level).</summary>
    private static async Task<bool> CanOverrideAsync(HttpContext http, CancellationToken ct) =>
        PermissionEndpoints.CurrentUserId(http) is { } user
        && await http.RequestServices.GetRequiredService<ErpPos.Identity.Application.PermissionService>()
            .GetModeAsync(user, FiscalPermissions.PeriodOverride, ct).ConfigureAwait(false) == ErpPos.Identity.Contracts.PermissionMode.Direct;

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
        app.MapPost(AccountingApi.Journals, async (CreateJournalRequest r, HttpContext http, AccountingService s, CancellationToken ct) =>
            Results.Ok(await s.CreateJournalAsync(r, await CanOverrideAsync(http, ct).ConfigureAwait(false), ct).ConfigureAwait(false)))
            .RequirePermission(AccountingPermissions.Journal);
        app.MapPost("/api/v1/accounting/journals/{id:guid}/reverse", async (Guid id, ReverseJournalRequest r, HttpContext http, AccountingService s, CancellationToken ct) =>
            Results.Ok(await s.ReverseAsync(id, r, await CanOverrideAsync(http, ct).ConfigureAwait(false), ct).ConfigureAwait(false)))
            .RequirePermission(AccountingPermissions.Journal);

        // Financial statements and prints (Phase 4 part 2).
        app.MapGet(ReportsApi.Report, async (string? kind, DateOnly? from, DateOnly? to, Guid? branchId, bool? compare, StatementsService s, CancellationToken ct) =>
        {
            var end = to ?? Today;
            return Results.Ok(await s.BuildAsync(kind ?? "trial_balance", from ?? new DateOnly(end.Year, 1, 1), end, branchId, compare ?? false, Lang, ct).ConfigureAwait(false));
        }).RequirePermission(AccountingPermissions.View);
        app.MapGet(ReportsApi.Print, async (string? kind, DateOnly? from, DateOnly? to, Guid? branchId, bool? compare, StatementsService s, CancellationToken ct) =>
        {
            var end = to ?? Today;
            var report = await s.BuildAsync(kind ?? "trial_balance", from ?? new DateOnly(end.Year, 1, 1), end, branchId, compare ?? false, Lang, ct).ConfigureAwait(false);
            return Pdf(await s.PrintAsync(report, ct).ConfigureAwait(false), report.Kind);
        }).RequirePermission(AccountingPermissions.View);
        app.MapGet("/api/v1/accounting/journals/{id:guid}/print", async (Guid id, StatementsService s, CancellationToken ct) =>
            await s.JournalVoucherAsync(id, Lang, ct).ConfigureAwait(false) is { } doc ? Pdf(doc, $"journal-{id:N}") : Results.NotFound())
            .RequirePermission(AccountingPermissions.View);

        // VAT settlement and bank reconciliation (Phase 4 part 3).
        app.MapPost(SettlementApi.VatSettlement, async (VatSettlementRequest r, ReconciliationService s, CancellationToken ct) =>
            Results.Ok(await s.SettleVatAsync(r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Journal);
        app.MapGet(ReconciliationApi.Statements, async (Guid? accountId, ReconciliationService s, CancellationToken ct) =>
            Results.Ok(await s.StatementsAsync(accountId, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.View);
        app.MapPost(ReconciliationApi.Statements, async (ImportStatementRequest r, ReconciliationService s, CancellationToken ct) =>
            Results.Ok(await s.ImportAsync(r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Journal);
        app.MapGet("/api/v1/accounting/bank-statements/{id:guid}", async (Guid id, ReconciliationService s, CancellationToken ct) =>
            await s.ReconciliationAsync(id, ct).ConfigureAwait(false) is { } r ? Results.Ok(r) : Results.NotFound()).RequirePermission(AccountingPermissions.View);
        app.MapPost("/api/v1/accounting/bank-statements/{id:guid}/auto-match", async (Guid id, ReconciliationService s, CancellationToken ct) =>
            Results.Ok(await s.AutoMatchAsync(id, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Journal);
        app.MapPost("/api/v1/accounting/bank-statement-lines/{id:guid}/match", async (Guid id, MatchLineRequest r, ReconciliationService s, CancellationToken ct) =>
            Results.Ok(await s.MatchAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Journal);

        // Recurring journals, journal import, budgets (Phase 4 part 3b).
        app.MapGet(RecurringApi.Templates, async (RecurringService s, CancellationToken ct) =>
            Results.Ok(await s.TemplatesAsync(ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.View);
        app.MapPost(RecurringApi.Templates, async (SaveRecurringJournalRequest r, RecurringService s, CancellationToken ct) =>
            Results.Ok(await s.SaveTemplateAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Journal);
        app.MapPut("/api/v1/accounting/recurring/{id:guid}", async (Guid id, SaveRecurringJournalRequest r, RecurringService s, CancellationToken ct) =>
            Results.Ok(await s.SaveTemplateAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Journal);
        app.MapPost(RecurringApi.RunDue, async (RecurringService s, CancellationToken ct) =>
            Results.Ok(await s.RunDueAsync(ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Journal);
        app.MapPost(RecurringApi.Import, async (ImportJournalsRequest r, RecurringService s, CancellationToken ct) =>
            Results.Ok(await s.ImportAsync(r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Journal);
        app.MapGet(RecurringApi.Budgets, async (int? year, Guid? branchId, RecurringService s, CancellationToken ct) =>
            Results.Ok(await s.BudgetsAsync(year ?? Today.Year, branchId, Lang, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.View);
        app.MapPut(RecurringApi.Budgets, async (SaveBudgetRequest r, RecurringService s, CancellationToken ct) =>
            Results.Ok(await s.SaveBudgetAsync(r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.Manage);

        // Fiscal years, periods, closing (Phase 4 part 1).
        app.MapGet(FiscalApi.Years, async (FiscalService s, CancellationToken ct) =>
            Results.Ok(await s.YearsAsync(ct).ConfigureAwait(false))).RequireAnyPermission(AccountingPermissions.View, FiscalPermissions.Close);
        app.MapPost(FiscalApi.Years, async (CreateFiscalYearRequest r, FiscalService s, CancellationToken ct) =>
            Results.Ok(await s.CreateYearAsync(r, ct).ConfigureAwait(false))).RequirePermission(FiscalPermissions.Close);
        app.MapPut("/api/v1/accounting/periods/{id:guid}", async (Guid id, SetPeriodStatusRequest r, FiscalService s, CancellationToken ct) =>
            Results.Ok(await s.SetPeriodAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(FiscalPermissions.Close);
        app.MapPost("/api/v1/accounting/fiscal-years/{id:guid}/close", async (Guid id, FiscalService s, CancellationToken ct) =>
            Results.Ok(await s.CloseYearAsync(id, ct).ConfigureAwait(false))).RequirePermission(FiscalPermissions.Close);
        app.MapPost("/api/v1/accounting/fiscal-years/{id:guid}/reopen", async (Guid id, FiscalService s, CancellationToken ct) =>
            Results.Ok(await s.ReopenYearAsync(id, ct).ConfigureAwait(false))).RequirePermission(FiscalPermissions.Close);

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

        // VAT (part 6): Modelo A and tax summary from the ledger's tax lines.
        app.MapPost(VatApi.ModeloA, async (VatReturnRequest r, VatService s, CancellationToken ct) =>
            Results.Ok(await s.ModeloAAsync(r, ct).ConfigureAwait(false))).RequirePermission(AccountingPermissions.View);
        app.MapPost(VatApi.ModeloAPrint, async (VatReturnRequest r, VatService s, CancellationToken ct) =>
            Pdf(await s.ModeloAPrintAsync(r, ct).ConfigureAwait(false), $"modelo-a-{r.Year}-{r.Month:00}")).RequirePermission(AccountingPermissions.View);
        app.MapGet(VatApi.TaxSummary, async (DateOnly? from, DateOnly? to, VatService s, CancellationToken ct) =>
        {
            var end = to ?? Today;
            return Results.Ok(await s.TaxSummaryAsync(from ?? new DateOnly(end.Year, end.Month, 1), end, ct).ConfigureAwait(false));
        }).RequirePermission(AccountingPermissions.View);
        app.MapGet(VatApi.TaxSummaryPrint, async (DateOnly? from, DateOnly? to, VatService s, CancellationToken ct) =>
        {
            var end = to ?? Today;
            var start = from ?? new DateOnly(end.Year, end.Month, 1);
            return Pdf(await s.TaxSummaryPrintAsync(start, end, ct).ConfigureAwait(false), $"tax-summary-{start:yyyyMMdd}-{end:yyyyMMdd}");
        }).RequirePermission(AccountingPermissions.View);
        return app;
    }

    private static IResult Pdf(ErpPos.Platform.Documents.RenderedDocument doc, string name) =>
        Results.Ok(new ErpPos.Settings.Contracts.RenderedDocumentDto($"{name}.pdf", Convert.ToBase64String(doc.Pdf), doc.Pages.Select(Convert.ToBase64String).ToList(),
            doc.RasterDpi));
}
