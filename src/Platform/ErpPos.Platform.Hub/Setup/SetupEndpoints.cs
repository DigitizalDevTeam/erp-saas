using System.Net;
using ErpPos.Identity.Application;
using ErpPos.Identity.Contracts;
using ErpPos.Identity.Domain;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using Microsoft.EntityFrameworkCore;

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
        app.MapPost(ErpPos.Platform.Contracts.CloudRoutes.Setup, RunCloudSetupAsync).AllowAnonymous();
        return app;
    }

    /// <summary>
    /// First run from ERP SaaS: the owner's e-mail and password connect this server to their company; the company,
    /// first branch and first admin (that person) are created from it, then everything is downloaded — users,
    /// products, tables, customers, stock — so every ERP SaaS user can sign in here and on the LAN PCs.
    /// </summary>
    private static async Task<IResult> RunCloudSetupAsync(
        ErpPos.Platform.Contracts.CloudSetupRequest request,
        HttpContext http,
        ISettingsSetup settings,
        IdentitySetupService identity,
        PermissionService permissions,
        ErpPos.Settings.Infrastructure.SettingsService settingsService,
        ErpPosDbContext db,
        Cloud.CloudClient client,
        Cloud.CloudLinkStore link,
        Cloud.CloudSyncService sync,
        ServerIdentity server,
        ServerInfoProvider info,
        CancellationToken ct)
    {
        if (http.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote))
        {
            return Results.Json(new SetupResult(false, null, "setup.local_only", "Setup can only be run on the server PC."),
                statusCode: StatusCodes.Status403Forbidden);
        }

        if (await settings.IsCompanyCreatedAsync(ct).ConfigureAwait(false))
        {
            return Results.Ok(new SetupResult(false, null, "setup.done", "This server is already set up."));
        }

        if (string.IsNullOrWhiteSpace(request.BaseUrl) || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
        {
            return Results.Ok(new SetupResult(false, null, "setup.required", "Enter the ERP SaaS address, e-mail and password."));
        }

        System.Text.Json.JsonElement answer;
        try
        {
            answer = await client.PairLoginAsync(request.BaseUrl, request.Email.Trim(), request.Password, server.ServerName,
                info.Current().AppVersion, ct).ConfigureAwait(false);
        }
        catch (Cloud.CloudException e)
        {
            return Results.Ok(new SetupResult(false, null, e.ErrorCode switch
            {
                "auth.failed" => "password.wrong",
                "pair.forbidden" => "cloud.forbidden",
                "cloud.certificate" => "cloud.certificate",
                _ => "cloud.connect",
            }, e.Message));
        }

        var companyName = answer.GetProperty("company").GetProperty("name").GetString() ?? "Company";
        var branchName = answer.GetProperty("branches").EnumerateArray().Select(b => b.GetProperty("name").GetString()).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))
            ?? companyName;
        var owner = answer.GetProperty("user");
        var ownerName = owner.GetProperty("name").GetString() ?? request.Email;

        // Company, branch and admin together (all or nothing). The branch takes the first ERP SaaS branch's name,
        // so the download links it to that branch; the admin is linked to the owner's ERP SaaS account.
        await using (var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            var company = await settings.CreateCompanyAsync(
                new CompanySetupData(companyName, null, "MZN", "pt", branchName, TimeZoneInfo.Local.Id), ct).ConfigureAwait(false);

            // Placeholder PIN nobody knows: the owner signs in with the ERP SaaS password (or the PIN set in ERP SaaS).
            var pin = System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000, 999999).ToString(System.Globalization.CultureInfo.InvariantCulture);
            await identity.CreateFirstAdminAsync(company.CompanyId, company.BranchId, ownerName, pin, "en", ct).ConfigureAwait(false);
            var admin = await db.Set<User>().SingleAsync(ct).ConfigureAwait(false);
            admin.ShowOnLogin = false;
            db.Add(new ErpPos.Platform.Data.Platform.CloudMapEntry("users", owner.GetProperty("id").GetInt64(), admin.Id) { CompanyId = company.CompanyId });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            await permissions.EnsureDefaultsAsync(ct).ConfigureAwait(false);
            await settingsService.EnsureDefaultsAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        await Cloud.CloudEndpoints.SaveLinkAsync(answer, request.BaseUrl, link, sync, ct).ConfigureAwait(false);

        // Everything now, before the first sign-in (later changes arrive every few seconds by themselves).
        await sync.RunCycleAsync(ct).ConfigureAwait(false);
        return Results.Ok(new SetupResult(true, null, null, null));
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
