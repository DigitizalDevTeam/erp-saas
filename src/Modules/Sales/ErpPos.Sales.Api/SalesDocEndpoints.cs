using ErpPos.Identity.Api;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Sales.Api;

/// <summary>Sales documents (Phase 3 part 3): quotation → invoice → delivery note → credit note, customer receipts and statements.</summary>
public static class SalesDocEndpoints
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    public static IEndpointRouteBuilder MapSalesDocEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(SalesDocApi.Documents, async (int? type, int? status, Guid? customerId, DateOnly? from, DateOnly? to, string? q, SalesDocService s, CancellationToken ct) =>
        {
            var end = to ?? Today;
            return Results.Ok(await s.ListAsync(type, status, customerId, from ?? end.AddDays(-90), end, q, ct).ConfigureAwait(false));
        }).RequirePermission(SalesDocPermissions.View);
        app.MapGet("/api/v1/sales/documents/{id:guid}", async (Guid id, SalesDocService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } d ? Results.Ok(d) : Results.NotFound()).RequirePermission(SalesDocPermissions.View);
        app.MapPost(SalesDocApi.Documents, async (SaveSalesDocumentRequest r, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.SaveDraftAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);
        app.MapPut("/api/v1/sales/documents/{id:guid}", async (Guid id, SaveSalesDocumentRequest r, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.SaveDraftAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);
        app.MapPost("/api/v1/sales/documents/{id:guid}/issue", async (Guid id, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.IssueAsync(id, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);
        app.MapPost("/api/v1/sales/documents/{id:guid}/convert", async (Guid id, ConvertSalesRequest r, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.ConvertAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);
        app.MapPost("/api/v1/sales/documents/{id:guid}/void", async (Guid id, VoidSalesRequest r, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.VoidAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);
        app.MapGet("/api/v1/sales/documents/{id:guid}/print", async (Guid id, SalesDocPrints prints, CancellationToken ct) =>
            await prints.PrintAsync(id, ct).ConfigureAwait(false) is { } doc ? Results.Ok(Dto(doc, $"sales-{id:N}")) : Results.NotFound())
            .RequirePermission(SalesDocPermissions.View);

        app.MapGet(SalesDocApi.Receipts, async (Guid? customerId, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.ReceiptsAsync(customerId, ct).ConfigureAwait(false))).RequireAnyPermission(SalesDocPermissions.View, SalesDocPermissions.Receive);
        app.MapPost(SalesDocApi.Receipts, async (CreateCustomerReceiptRequest r, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.ReceiveAsync(r, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Receive);
        app.MapPost("/api/v1/sales/receipts/{id:guid}/void", async (Guid id, SalesDocService s, CancellationToken ct) =>
            Results.Ok(await s.VoidReceiptAsync(id, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Receive);

        app.MapGet("/api/v1/sales/customers/{id:guid}/statement", async (Guid id, SalesDocService s, CancellationToken ct) =>
            await s.StatementAsync(id, ct).ConfigureAwait(false) is { } st ? Results.Ok(st) : Results.NotFound())
            .RequireAnyPermission(SalesDocPermissions.View, SalesPermissions.CustomersView);
        app.MapGet("/api/v1/sales/customers/{id:guid}/statement/print", async (Guid id, SalesDocPrints prints, CancellationToken ct) =>
            await prints.StatementAsync(id, ct).ConfigureAwait(false) is { } doc ? Results.Ok(Dto(doc, $"statement-{id:N}")) : Results.NotFound())
            .RequireAnyPermission(SalesDocPermissions.View, SalesPermissions.CustomersView);
        app.MapGet(SalesTargetApi.Targets, async (int? year, SalesTargetService s, CancellationToken ct) =>
            Results.Ok(await s.YearAsync(year ?? Today.Year, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.View);
        app.MapPut(SalesTargetApi.Targets, async (SaveSalesTargetRequest r, SalesTargetService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(r, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);

        // Email a document or a statement (PDF attached, sent by the Hub outbox).
        app.MapPost("/api/v1/sales/documents/{id:guid}/email", async (Guid id, ErpPos.Settings.Contracts.EmailDocumentRequest r, SalesDocService s, SalesDocPrints prints,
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
                $"{doc.Summary.Number.Replace('/', '-')}.pdf", pdf.Pdf, SalesDocService.DocumentSource, id), ct).ConfigureAwait(false));
        }).RequirePermission(SalesDocPermissions.View);
        app.MapPost("/api/v1/sales/customers/{id:guid}/statement/email", async (Guid id, ErpPos.Settings.Contracts.EmailDocumentRequest r, SalesDocPrints prints,
            ErpPos.Settings.Contracts.IEmailOutbox outbox, ErpPos.Platform.Documents.IDocumentBrandingSource branding, CancellationToken ct) =>
        {
            var pdf = await prints.StatementAsync(id, ct).ConfigureAwait(false);
            if (pdf is null)
            {
                return Results.NotFound();
            }

            var company = (await branding.GetAsync(ct).ConfigureAwait(false)).CompanyName;
            return Results.Ok(await outbox.EnqueueAsync(new ErpPos.Settings.Contracts.EmailMessage(r.To, $"Statement — {company}",
                string.IsNullOrWhiteSpace(r.Message) ? $"Please find attached your statement.\n\n{company}" : r.Message.Trim(), "statement.pdf", pdf.Pdf, "statement", id), ct)
                .ConfigureAwait(false));
        }).RequireAnyPermission(SalesDocPermissions.View, SalesPermissions.CustomersView);

        // ---- recurring billing (billing contracts) ----
        app.MapGet(BillingApi.Contracts, async (int? status, BillingService s, CancellationToken ct) =>
            Results.Ok(await s.ListAsync(status, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.View);
        app.MapGet(BillingApi.Upcoming, async (int? days, BillingService s, CancellationToken ct) =>
            Results.Ok(await s.UpcomingAsync(days ?? 7, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.View);
        app.MapPost(BillingApi.Run, async (BillingService s, CancellationToken ct) =>
            Results.Ok(await s.RunDueAsync(null, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);
        app.MapPost(BillingApi.Contracts, async (SaveBillingContractRequest r, BillingService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);
        app.MapGet("/api/v1/sales/contracts/{id:guid}", async (Guid id, BillingService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } c ? Results.Ok(c) : Results.NotFound()).RequirePermission(SalesDocPermissions.View);
        app.MapPut("/api/v1/sales/contracts/{id:guid}", async (Guid id, SaveBillingContractRequest r, BillingService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);
        app.MapPost("/api/v1/sales/contracts/{id:guid}/status", async (Guid id, BillingStatusRequest r, BillingService s, CancellationToken ct) =>
            Results.Ok(await s.SetStatusAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesDocPermissions.Manage);
        return app;
    }

    private static ErpPos.Settings.Contracts.RenderedDocumentDto Dto(ErpPos.Platform.Documents.RenderedDocument doc, string name) =>
        new($"{name}.pdf", Convert.ToBase64String(doc.Pdf), doc.Pages.Select(Convert.ToBase64String).ToList(), doc.RasterDpi);
}
