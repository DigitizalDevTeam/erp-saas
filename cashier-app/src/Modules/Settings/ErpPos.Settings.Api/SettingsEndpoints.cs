using ErpPos.Identity.Api;
using ErpPos.Settings.Contracts;
using ErpPos.Settings.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Settings.Api;

/// <summary>Settings API. Reading is open to logged-in users (documents need it); changing needs "settings.manage".</summary>
public static class SettingsEndpoints
{
    private const string Manage = "settings.manage";

    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(SettingsApi.Company, async (SettingsService s, CancellationToken ct) =>
            await s.GetCompanyAsync(ct).ConfigureAwait(false) is { } c ? Results.Ok(c) : Results.NotFound());
        app.MapPut(SettingsApi.Company, async (CompanyDto dto, SettingsService s, CancellationToken ct) =>
            Results.Ok(await s.SaveCompanyAsync(dto, ct).ConfigureAwait(false))).RequirePermission(Manage);

        app.MapGet(SettingsApi.CompanyLogo, async (SettingsService s, CancellationToken ct) =>
            await s.GetLogoAsync(ct).ConfigureAwait(false) is { } logo ? Results.File(logo.Bytes, logo.ContentType) : Results.NotFound());
        app.MapPut(SettingsApi.CompanyLogo, async (LogoUpload upload, SettingsService s, CancellationToken ct) =>
            Results.Ok(await s.SaveLogoAsync(upload, ct).ConfigureAwait(false))).RequirePermission(Manage);

        app.MapGet(SettingsApi.AllBranches, async (SettingsService s, CancellationToken ct) =>
            Results.Ok(await s.ListBranchesAsync(ct).ConfigureAwait(false)));
        app.MapPost(SettingsApi.AllBranches, async (SaveBranchRequest r, SettingsService s, CancellationToken ct) =>
            Results.Ok(await s.SaveBranchAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(Manage);
        app.MapPut(SettingsApi.AllBranches + "/{id:guid}", async (Guid id, SaveBranchRequest r, SettingsService s, CancellationToken ct) =>
            Results.Ok(await s.SaveBranchAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(Manage);

        app.MapGet(SettingsApi.Taxes, async (SettingsService s, CancellationToken ct) =>
            Results.Ok(await s.ListTaxesAsync(ct).ConfigureAwait(false)));
        app.MapPost(SettingsApi.Taxes, async (SaveTaxRequest r, SettingsService s, CancellationToken ct) =>
            Results.Ok(await s.SaveTaxAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(Manage);
        app.MapPut(SettingsApi.Taxes + "/{id:guid}", async (Guid id, SaveTaxRequest r, SettingsService s, CancellationToken ct) =>
            Results.Ok(await s.SaveTaxAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(Manage);

        app.MapGet(SettingsApi.Numbering, async (SettingsService s, CancellationToken ct) =>
            Results.Ok(await s.ListNumberingAsync(ct).ConfigureAwait(false)));
        app.MapPut(SettingsApi.Numbering, async (SaveNumberingRequest r, SettingsService s, CancellationToken ct) =>
            Results.Ok(await s.SaveNumberingAsync(r, ct).ConfigureAwait(false))).RequirePermission(Manage);

        // Printers on the server PC shared with the LAN. The list and the share switch are admin;
        // shared printers and printing are open to any logged-in PC.
        app.MapGet(PrinterApi.ServerPrinters, async (PrinterService p, CancellationToken ct) =>
            Results.Ok(await p.ListServerAsync(ct).ConfigureAwait(false))).RequirePermission(Manage);
        app.MapPut(PrinterApi.ServerPrinters, async (SaveSharedPrinterRequest r, PrinterService p, CancellationToken ct) =>
            Results.Ok(await p.SaveAsync(r, ct).ConfigureAwait(false))).RequirePermission(Manage);
        app.MapGet(PrinterApi.SharedPrinters, async (PrinterService p, CancellationToken ct) =>
            Results.Ok(await p.ListSharedAsync(ct).ConfigureAwait(false)));
        app.MapPost(PrinterApi.Print, async (ServerPrintRequest r, PrinterService p, CancellationToken ct) =>
            Results.Ok(await p.PrintAsync(r, ct: ct).ConfigureAwait(false)));
        app.MapPost(PrinterApi.TestPrint, async (ServerPrintRequest r, PrinterService p, CancellationToken ct) =>
            Results.Ok(await p.PrintAsync(r, allowUnshared: true, ct).ConfigureAwait(false))).RequirePermission(Manage);

        // Printer per print slot for the calling PC.
        app.MapGet(DevicePrinterApi.ThisPc, async (ErpPos.SharedKernel.ICurrentActor actor, DevicePrinterService s, CancellationToken ct) =>
            actor.DeviceId is { } pc ? Results.Ok(await s.GetAsync(pc, ct).ConfigureAwait(false)) : Results.Unauthorized());
        app.MapPut(DevicePrinterApi.ThisPc, async (DevicePrinterDto dto, ErpPos.SharedKernel.ICurrentActor actor, DevicePrinterService s, CancellationToken ct) =>
            actor.DeviceId is { } pc ? Results.Ok(await s.SaveAsync(pc, dto, ct).ConfigureAwait(false)) : Results.Unauthorized()).RequirePermission(Manage);

        // Sample documents (branding check / test print). Any logged-in user may print a test page.
        app.MapGet(SettingsApi.SampleDocument, async (string format, ErpPos.Platform.Documents.IDocumentBrandingSource branding, CancellationToken ct) =>
        {
            var paper = format switch
            {
                "roll80" => ErpPos.Platform.Documents.PaperFormat.Roll80,
                "label" => ErpPos.Platform.Documents.PaperFormat.Label,
                _ => ErpPos.Platform.Documents.PaperFormat.A4,
            };
            var doc = ErpPos.Platform.Documents.SampleDocuments.Create(paper, await branding.GetAsync(ct).ConfigureAwait(false));
            return Results.Ok(new RenderedDocumentDto($"sample-{format}.pdf", Convert.ToBase64String(doc.Pdf),
                doc.Pages.Select(Convert.ToBase64String).ToList(), doc.RasterDpi));
        });

        // Email (Hub outbox).
        app.MapGet(EmailApi.Settings, async (EmailService s, CancellationToken ct) =>
            Results.Ok(await s.GetSettingsAsync(ct).ConfigureAwait(false))).RequirePermission(Manage);
        app.MapPut(EmailApi.Settings, async (SaveEmailSettingsRequest r, EmailService s, CancellationToken ct) =>
            Results.Ok(await s.SaveSettingsAsync(r, ct).ConfigureAwait(false))).RequirePermission(Manage);
        app.MapPost(EmailApi.Test, async (SendTestEmailRequest r, EmailService s, CancellationToken ct) =>
            Results.Ok(await s.TestAsync(r, ct).ConfigureAwait(false))).RequirePermission(Manage);
        app.MapGet(EmailApi.Outbox, async (int? status, EmailService s, CancellationToken ct) =>
            Results.Ok(await s.OutboxAsync(status, ct).ConfigureAwait(false))).RequirePermission(Manage);
        app.MapPost("/api/v1/settings/email/outbox/{id:guid}/retry", async (Guid id, EmailService s, CancellationToken ct) =>
            Results.Ok(await s.RetryAsync(id, ct).ConfigureAwait(false))).RequirePermission(Manage);

        return app;
    }
}
