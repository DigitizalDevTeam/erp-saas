using ErpPos.Identity.Api;
using ErpPos.Purchases.Contracts;
using ErpPos.Purchases.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Purchases.Api;

/// <summary>Purchases (Phase 3 part 1): vendors, purchase documents, supplier payments.</summary>
public static class PurchasesEndpoints
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    public static IEndpointRouteBuilder MapPurchasesEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(PurchasesApi.Vendors, async (string? q, bool? includeInactive, PurchaseService s, CancellationToken ct) =>
            Results.Ok(await s.VendorsAsync(q, includeInactive ?? false, ct).ConfigureAwait(false))).RequireAnyPermission(PurchasesPermissions.View, PurchasesPermissions.Manage);
        app.MapPost(PurchasesApi.Vendors, async (SaveVendorRequest r, PurchaseService s, CancellationToken ct) =>
            Results.Ok(await s.SaveVendorAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(PurchasesPermissions.Manage);
        app.MapPut(PurchasesApi.Vendors + "/{id:guid}", async (Guid id, SaveVendorRequest r, PurchaseService s, CancellationToken ct) =>
            Results.Ok(await s.SaveVendorAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(PurchasesPermissions.Manage);
        app.MapGet("/api/v1/purchases/vendors/{id:guid}/statement", async (Guid id, PurchaseService s, CancellationToken ct) =>
            await s.StatementAsync(id, ct).ConfigureAwait(false) is { } st ? Results.Ok(st) : Results.NotFound()).RequirePermission(PurchasesPermissions.View);

        app.MapGet(PurchasesApi.Documents, async (int? type, int? status, Guid? vendorId, DateOnly? from, DateOnly? to, string? q, PurchaseService s, CancellationToken ct) =>
        {
            var end = to ?? Today;
            return Results.Ok(await s.ListAsync(type, status, vendorId, from ?? end.AddDays(-90), end, q, ct).ConfigureAwait(false));
        }).RequirePermission(PurchasesPermissions.View);
        app.MapGet("/api/v1/purchases/documents/{id:guid}", async (Guid id, PurchaseService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } d ? Results.Ok(d) : Results.NotFound()).RequirePermission(PurchasesPermissions.View);
        app.MapPost(PurchasesApi.Documents, async (SavePurchaseDocumentRequest r, PurchaseService s, CancellationToken ct) =>
            Results.Ok(await s.SaveDraftAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(PurchasesPermissions.Manage);
        app.MapPut("/api/v1/purchases/documents/{id:guid}", async (Guid id, SavePurchaseDocumentRequest r, PurchaseService s, CancellationToken ct) =>
            Results.Ok(await s.SaveDraftAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(PurchasesPermissions.Manage);
        app.MapPost("/api/v1/purchases/documents/{id:guid}/issue", async (Guid id, PurchaseService s, CancellationToken ct) =>
            Results.Ok(await s.IssueAsync(id, ct).ConfigureAwait(false))).RequirePermission(PurchasesPermissions.Manage);
        app.MapPost("/api/v1/purchases/documents/{id:guid}/convert", async (Guid id, ConvertDocumentRequest r, PurchaseService s, CancellationToken ct) =>
            Results.Ok(await s.ConvertAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(PurchasesPermissions.Manage);
        app.MapPost("/api/v1/purchases/documents/{id:guid}/void", async (Guid id, VoidPurchaseRequest r, PurchaseService s, CancellationToken ct) =>
            Results.Ok(await s.VoidAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(PurchasesPermissions.Manage);

        app.MapGet("/api/v1/purchases/documents/{id:guid}/print", async (Guid id, PurchasePrints prints, CancellationToken ct) =>
            await prints.PrintAsync(id, ct).ConfigureAwait(false) is { } doc
                ? Results.Ok(new ErpPos.Settings.Contracts.RenderedDocumentDto($"purchase-{id:N}.pdf", Convert.ToBase64String(doc.Pdf),
                    doc.Pages.Select(Convert.ToBase64String).ToList(), doc.RasterDpi))
                : Results.NotFound()).RequirePermission(PurchasesPermissions.View);

        app.MapPost("/api/v1/purchases/documents/{id:guid}/email", async (Guid id, ErpPos.Settings.Contracts.EmailDocumentRequest r, PurchaseService s, PurchasePrints prints,
            ErpPos.Settings.Contracts.IEmailOutbox outbox, ErpPos.Platform.Documents.IDocumentBrandingSource branding, CancellationToken ct) =>
        {
            var doc = await s.GetAsync(id, ct).ConfigureAwait(false);
            var pdf = doc is null ? null : await prints.PrintAsync(id, ct).ConfigureAwait(false);
            if (doc is null || pdf is null || doc.Summary.Number.Length == 0)
            {
                return Results.Ok(ErpPos.Settings.Contracts.EmailResult.Fail("email.document", "Only an issued document can be emailed."));
            }

            var company = (await branding.GetAsync(ct).ConfigureAwait(false)).CompanyName;
            var body = string.IsNullOrWhiteSpace(r.Message) ? $"Please find attached document {doc.Summary.Number}.\n\n{company}" : r.Message.Trim();
            return Results.Ok(await outbox.EnqueueAsync(new ErpPos.Settings.Contracts.EmailMessage(r.To, $"{doc.Summary.Number} — {company}", body,
                $"{doc.Summary.Number.Replace('/', '-')}.pdf", pdf.Pdf, PurchaseService.DocumentSource, id), ct).ConfigureAwait(false));
        }).RequirePermission(PurchasesPermissions.View);

        // Expenses (part 5).
        app.MapGet(ExpensesApi.Categories, async (ExpenseService s, CancellationToken ct) =>
            Results.Ok(await s.CategoriesAsync(ct).ConfigureAwait(false))).RequireAnyPermission(PurchasesPermissions.View, PurchasesPermissions.Manage, "accounting.manage");
        app.MapPost(ExpensesApi.Categories, async (SaveExpenseCategoryRequest r, ExpenseService s, CancellationToken ct) =>
            Results.Ok(await s.SaveCategoryAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(PurchasesPermissions.Manage);
        app.MapPut(ExpensesApi.Categories + "/{id:guid}", async (Guid id, SaveExpenseCategoryRequest r, ExpenseService s, CancellationToken ct) =>
            Results.Ok(await s.SaveCategoryAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(PurchasesPermissions.Manage);
        app.MapGet(ExpensesApi.Expenses, async (DateOnly? from, DateOnly? to, Guid? categoryId, ExpenseService s, CancellationToken ct) =>
        {
            var end = to ?? Today;
            return Results.Ok(await s.ListAsync(from ?? end.AddDays(-30), end, categoryId, ct).ConfigureAwait(false));
        }).RequirePermission(PurchasesPermissions.View);
        app.MapPost(ExpensesApi.Expenses, async (CreateExpenseRequest r, ExpenseService s, CancellationToken ct) =>
            Results.Ok(await s.CreateAsync(r, ct).ConfigureAwait(false))).RequirePermission(PurchasesPermissions.Pay);
        app.MapPost("/api/v1/purchases/expenses/{id:guid}/void", async (Guid id, VoidPurchaseRequest r, ExpenseService s, CancellationToken ct) =>
            Results.Ok(await s.VoidAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(PurchasesPermissions.Pay);
        app.MapGet("/api/v1/purchases/expenses/{id:guid}/print", async (Guid id, ExpenseService s, CancellationToken ct) =>
            await s.PrintAsync(id, ct).ConfigureAwait(false) is { } doc
                ? Results.Ok(new ErpPos.Settings.Contracts.RenderedDocumentDto($"expense-{id:N}.pdf", Convert.ToBase64String(doc.Pdf),
                    doc.Pages.Select(Convert.ToBase64String).ToList(), doc.RasterDpi))
                : Results.NotFound()).RequirePermission(PurchasesPermissions.View);

        app.MapGet(PurchasesApi.Payments, async (Guid? vendorId, PurchaseService s, CancellationToken ct) =>
            Results.Ok(await s.PaymentsAsync(vendorId, ct).ConfigureAwait(false))).RequireAnyPermission(PurchasesPermissions.View, PurchasesPermissions.Pay);
        app.MapPost(PurchasesApi.Payments, async (CreateSupplierPaymentRequest r, PurchaseService s, CancellationToken ct) =>
            Results.Ok(await s.PayAsync(r, ct).ConfigureAwait(false))).RequirePermission(PurchasesPermissions.Pay);
        app.MapPost("/api/v1/purchases/payments/{id:guid}/void", async (Guid id, PurchaseService s, CancellationToken ct) =>
            Results.Ok(await s.VoidPaymentAsync(id, ct).ConfigureAwait(false))).RequirePermission(PurchasesPermissions.Pay);
        return app;
    }
}
