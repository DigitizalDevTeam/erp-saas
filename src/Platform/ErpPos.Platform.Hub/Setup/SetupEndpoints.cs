using System.Net;
using ErpPos.Identity.Application;
using ErpPos.Identity.Contracts;
using ErpPos.Identity.Domain;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;

namespace ErpPos.Platform.Hub.Setup;

/// <summary>
/// First-run setup (PLAN §2.3 step 4): company, first branch and the first admin.
/// Only allowed once, and only from the server PC itself (localhost) — never over the network.
/// This is the only way an account is created without an admin (no sign-up anywhere).
/// </summary>
public static class SetupEndpoints
{
    public static IEndpointRouteBuilder MapSetupEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(IdentityRoutes.SetupStatus, async (ISettingsSetup settings, CancellationToken ct) =>
                Results.Ok(new SetupStatus(await settings.IsCompanyCreatedAsync(ct).ConfigureAwait(false))))
            .AllowAnonymous();

        app.MapPost(IdentityRoutes.Setup, RunSetupAsync).AllowAnonymous();
        return app;
    }

    private static async Task<IResult> RunSetupAsync(
        SetupRequest request,
        HttpContext http,
        ISettingsSetup settings,
        IdentitySetupService identity,
        PermissionService permissions,
        ErpPos.Settings.Infrastructure.SettingsService settingsService,
        ErpPosDbContext db,
        CancellationToken ct)
    {
        if (http.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote))
        {
            return Results.Json(
                new SetupResult(false, null, "setup.local_only", "Setup can only be run on the server PC."),
                statusCode: StatusCodes.Status403Forbidden);
        }

        if (await settings.IsCompanyCreatedAsync(ct).ConfigureAwait(false))
        {
            return Results.Ok(new SetupResult(false, null, "setup.done", "This server is already set up."));
        }

        if (string.IsNullOrWhiteSpace(request.CompanyName) || string.IsNullOrWhiteSpace(request.BranchName)
            || string.IsNullOrWhiteSpace(request.AdminName))
        {
            return Results.Ok(new SetupResult(false, null, "setup.required", "Company, branch and admin name are required."));
        }

        var pinCheck = PinPolicy.Validate(request.AdminPin);
        if (!pinCheck.IsSuccess)
        {
            return Results.Ok(new SetupResult(false, null, pinCheck.Error!.Code, pinCheck.Error.Message));
        }

        // Company, branch and admin are created together: all or nothing.
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var company = await settings.CreateCompanyAsync(
            new CompanySetupData(
                request.CompanyName, request.TaxNumber,
                string.IsNullOrWhiteSpace(request.BaseCurrency) ? "MZN" : request.BaseCurrency,
                request.DocumentLanguage is "en" ? "en" : "pt",
                request.BranchName,
                TimeZoneInfo.Local.Id),
            ct).ConfigureAwait(false);

        var recoveryKey = await identity.CreateFirstAdminAsync(
            company.CompanyId, company.BranchId, request.AdminName, request.AdminPin,
            "en", ct).ConfigureAwait(false); // app language (English by default); documents use the company's document language
        await permissions.EnsureDefaultsAsync(ct).ConfigureAwait(false);
        await settingsService.EnsureDefaultsAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);

        return Results.Ok(new SetupResult(true, recoveryKey, null, null));
    }
}
