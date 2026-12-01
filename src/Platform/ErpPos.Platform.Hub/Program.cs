using ErpPos.Identity.Api;
using ErpPos.Identity.Application;
using ErpPos.Platform.Contracts;
using ErpPos.Platform.Data;
using ErpPos.Platform.Hub;
using ErpPos.Platform.Hub.Auth;
using ErpPos.Platform.Hub.Setup;
using ErpPos.Platform.Migrations;
using ErpPos.Settings.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

// An installed server keeps its own settings (database connection, tool folder) in the data folder,
// written by ErpPos.ServerSetup; they override the defaults shipped next to the program.
builder.Configuration.AddJsonFile(
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ErpPos", "hub", "hub.json"),
    optional: true, reloadOnChange: false);

// Runs as the "ErpPosHub" Windows service when installed; as a console app in development.
builder.Host.UseWindowsService(o => o.ServiceName = "ErpPosHub");

var hubOptions = builder.Configuration.GetSection("Hub").Get<HubOptions>() ?? new HubOptions();
// HTTPS only, with the server's own certificate (PCs pin its fingerprint when they pair).
var serverCertificate = ErpPos.Platform.Hub.Auth.ServerCertificate.LoadOrCreate(hubOptions.ResolvedDataDirectory, Environment.MachineName);
builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(hubOptions.Port, listen => listen.UseHttps(serverCertificate)));
builder.Services.AddSingleton<ErpPos.Identity.Application.IServerFingerprint>(new ServerFingerprint(ServerTrust.Fingerprint(serverCertificate)));

builder.Services.AddSingleton(hubOptions);
builder.Services.AddSingleton(_ => ServerIdentity.LoadOrCreate(hubOptions.ResolvedDataDirectory));
builder.Services.AddSingleton<ServerInfoProvider>();
builder.Services.AddHostedService<DiscoveryResponder>();
builder.Services.AddSignalR();
builder.Services.AddSingleton<ErpPos.Platform.Data.Platform.ILivePush, SignalRLivePush>();

// Who is acting: user from the login token, PC from the device key (DeviceGate).
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<HttpCurrentActor>();
builder.Services.AddScoped<ErpPos.SharedKernel.ICurrentActor>(sp => sp.GetRequiredService<HttpCurrentActor>());

// Database + modules (each module adds its tables and services).
var connection = builder.Configuration.GetConnectionString("Main")
    ?? throw new InvalidOperationException("ConnectionStrings:Main is not configured.");
builder.Services.AddErpPosData(connection, typeof(DesignTimeFactory).Assembly.GetName().Name!);
builder.Services.AddSettingsModule();
ErpPos.Hrm.Infrastructure.HrmModule.AddHrmModule(builder.Services);
ErpPos.Inventory.Infrastructure.InventoryModule.AddInventoryModule(builder.Services);
ErpPos.Sales.Infrastructure.SalesModule.AddSalesModule(builder.Services);
ErpPos.Treasury.Infrastructure.TreasuryModule.AddTreasuryModule(builder.Services);
ErpPos.Accounting.Infrastructure.AccountingModule.AddAccountingModule(builder.Services);
ErpPos.Purchases.Infrastructure.PurchasesModule.AddPurchasesModule(builder.Services);
builder.Services.AddHostedService<ErpPos.Platform.Hub.StockCheckScheduler>();
builder.Services.AddHostedService<ErpPos.Platform.Hub.OutboxSender>();
builder.Services.AddHostedService<ErpPos.Platform.Hub.RecurringScheduler>();
builder.Services.AddHostedService<ErpPos.Platform.Hub.BillingScheduler>();
// Encryption keys for secrets stored in the database (email password), kept with the Hub data.
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(hubOptions.ResolvedDataDirectory, "keys")))
    .SetApplicationName("ErpPos");
builder.Services.AddSingleton<ErpPos.Settings.Contracts.IServerPrinterDriver, ErpPos.Platform.Hub.Printing.WindowsPrinterDriver>();
builder.Services.AddSingleton(new ErpPos.Platform.Data.FileStore(Path.Combine(hubOptions.ResolvedDataDirectory, "files")));
ErpPos.Platform.Hub.Backups.BackupEndpoints.AddBackups(builder.Services);
builder.Services.AddIdentityModule();

// Session tokens (PIN login → JWT).
var jwtKey = JwtKey.LoadOrCreate(hubOptions.ResolvedDataDirectory);
builder.Services.AddSingleton(jwtKey);
builder.Services.AddSingleton<ITokenIssuer, JwtTokenIssuer>();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = JwtTokenIssuer.Issuer,
            ValidAudience = JwtTokenIssuer.Issuer,
            IssuerSigningKey = jwtKey.SecurityKey,
            ClockSkew = TimeSpan.FromMinutes(2),
        };

        // SignalR WebSockets may carry the token in the query string.
        o.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var token = context.Request.Query["access_token"].ToString();
                if (!string.IsNullOrEmpty(token) && context.HttpContext.Request.Path.StartsWithSegments(LiveHub.Path))
                {
                    context.Token = token;
                }

                return Task.CompletedTask;
            },
        };
    });
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser().Build()); // everything needs login unless marked AllowAnonymous

var app = builder.Build();

// Bring the database schema up to date before serving. An update of an existing database is
// backed up first (AUDIT D18); without a successful backup the schema is not touched.
await using (var scope = app.Services.CreateAsyncScope())
{
    var database = scope.ServiceProvider.GetRequiredService<ErpPosDbContext>().Database;
    var pending = (await database.GetPendingMigrationsAsync().ConfigureAwait(false)).Any();
    var existing = (await database.GetAppliedMigrationsAsync().ConfigureAwait(false)).Any();
    if (pending && existing)
    {
        var backups = app.Services.GetRequiredService<ErpPos.Platform.Hub.Backups.BackupService>();
        var result = await backups.CreateAsync(ErpPos.Platform.Contracts.BackupKinds.BeforeUpdate).ConfigureAwait(false);
        if (!result.Success && result.ErrorCode != "backup.no_tool")
        {
            throw new InvalidOperationException("The backup before the database update failed, so the update was not applied: " + result.ErrorMessage);
        }
    }

    await database.MigrateAsync().ConfigureAwait(false);
    // New permissions from new modules get their default levels for every role.
    await scope.ServiceProvider.GetRequiredService<PermissionService>().EnsureDefaultsAsync().ConfigureAwait(false);
    await scope.ServiceProvider.GetRequiredService<SettingsService>().EnsureDefaultsAsync().ConfigureAwait(false);
    await scope.ServiceProvider.GetRequiredService<ErpPos.Inventory.Infrastructure.InventorySetupService>().EnsureDefaultsAsync().ConfigureAwait(false);
    await scope.ServiceProvider.GetRequiredService<ErpPos.Accounting.Infrastructure.AccountingService>().EnsureDefaultsAsync().ConfigureAwait(false);
    await scope.ServiceProvider.GetRequiredService<ErpPos.Accounting.Infrastructure.FixedAssetService>().EnsureDefaultsAsync().ConfigureAwait(false);
    await scope.ServiceProvider.GetRequiredService<ErpPos.Hrm.Infrastructure.PayrollService>().EnsureDefaultsAsync().ConfigureAwait(false);
    await scope.ServiceProvider.GetRequiredService<ErpPos.Hrm.Infrastructure.TimeService>().EnsureDefaultsAsync().ConfigureAwait(false);
}

app.UseMiddleware<ErpPos.Platform.Hub.Backups.MaintenanceGate>();
app.UseMiddleware<ErpPos.Platform.Hub.LedgerErrors>();
app.UseMiddleware<DeviceGate>();
app.UseAuthentication();
app.UseAuthorization();

// Documents print in the language selected on the PC that asks (Accept-Language).
app.Use(async (context, next) =>
{
    context.RequestServices.GetService<ErpPos.Platform.Documents.DocumentLanguage>()?.SetFromHeader(context.Request.Headers.AcceptLanguage.ToString());
    await next(context).ConfigureAwait(false);
});
ErpPos.Inventory.Api.RuleEndpoints.UseLowStockAlerts(app);

app.MapGet(ApiRoutes.Health, () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapGet(ApiRoutes.ServerInfo, (ServerInfoProvider info) => Results.Ok(info.Current())).AllowAnonymous();
app.MapHub<LiveUpdatesHub>(LiveHub.Path);
app.MapSetupEndpoints();
app.MapIdentityEndpoints();
app.MapDeviceEndpoints();
app.MapUserEndpoints();
app.MapPermissionEndpoints();
app.MapPlatformEndpoints();
ErpPos.Platform.Hub.Backups.BackupEndpoints.MapBackupEndpoints(app);
ErpPos.Hrm.Api.HrmEndpoints.MapHrmEndpoints(app);
ErpPos.Hrm.Api.PayrollEndpoints.MapPayrollEndpoints(app);
ErpPos.Hrm.Api.TimeEndpoints.MapTimeEndpoints(app);
ErpPos.Inventory.Api.InventoryEndpoints.MapInventoryEndpoints(app);
ErpPos.Inventory.Api.StockEndpoints.MapStockEndpoints(app);
ErpPos.Inventory.Api.TransferEndpoints.MapTransferEndpoints(app);
ErpPos.Inventory.Api.CompositionEndpoints.MapCompositionEndpoints(app);
ErpPos.Inventory.Api.PrintEndpoints.MapInventoryPrintEndpoints(app);
ErpPos.Inventory.Api.RuleEndpoints.MapStockRuleEndpoints(app);
ErpPos.Inventory.Api.ProductionEndpoints.MapProductionEndpoints(app);
ErpPos.Sales.Api.SalesEndpoints.MapSalesEndpoints(app);
ErpPos.Sales.Api.SalesDocEndpoints.MapSalesDocEndpoints(app);
ErpPos.Treasury.Api.TreasuryEndpoints.MapTreasuryEndpoints(app);
ErpPos.Treasury.Api.TreasuryEndpoints.MapPaymentEndpoints(app);
ErpPos.Accounting.Api.AccountingEndpoints.MapAccountingEndpoints(app);
ErpPos.Accounting.Api.AssetEndpoints.MapAssetEndpoints(app);
ErpPos.Purchases.Api.PurchasesEndpoints.MapPurchasesEndpoints(app);
ErpPos.Settings.Api.SettingsEndpoints.MapSettingsEndpoints(app);
app.MapGet(ErpPos.Settings.Contracts.SettingsRoutes.Branches, async (ErpPos.Settings.Contracts.IBranchDirectory branches, CancellationToken ct) =>
    Results.Ok(await branches.ListActiveAsync(ct).ConfigureAwait(false)));

await app.RunAsync().ConfigureAwait(false);
