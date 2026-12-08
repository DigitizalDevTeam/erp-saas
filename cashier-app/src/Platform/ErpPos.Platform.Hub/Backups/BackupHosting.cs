using System.Net;
using ErpPos.Identity.Api;
using ErpPos.Identity.Application;
using ErpPos.Platform.Contracts;
using ErpPos.Platform.Data.Platform;

namespace ErpPos.Platform.Hub.Backups;

/// <summary>Runs the daily automatic backup (checks once a minute; catches up after the PC was off).</summary>
internal sealed partial class BackupScheduler(BackupService backups, IServiceScopeFactory scopes, ILogger<BackupScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                var now = DateTime.Now;
                if (backups.NextDailyUtc(now) is { } next && next <= now.ToUniversalTime() && !backups.IsBusy)
                {
                    var result = await backups.CreateAsync(BackupKinds.Daily, stoppingToken).ConfigureAwait(false);
                    if (!result.Success)
                    {
                        await NotifyFailureAsync(result.ErrorMessage, stoppingToken).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogSchedulerError(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    /// <summary>A failed automatic backup must not go unnoticed: admins get a notification.</summary>
    private async Task NotifyFailureAsync(string? reason, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<INotifier>()
            .NotifyPermissionAsync("backup.manage", new NotificationMessage("backup.failed", "Notify_backup_failed", reason, "backups"), ct)
            .ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Backup scheduler error")]
    private static partial void LogSchedulerError(ILogger logger, Exception ex);
}

/// <summary>During a restore every request (except health) gets 503 "maintenance".</summary>
internal sealed class MaintenanceGate(RequestDelegate next, MaintenanceState state)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (state.IsOn && !context.Request.Path.StartsWithSegments(ApiRoutes.Health))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new { error = "maintenance" }).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }
}

internal static class BackupEndpoints
{
    private const string Manage = "backup.manage";

    /// <summary>Uploaded backups can be large (database + documents).</summary>
    private const long MaxUploadBytes = 4L * 1024 * 1024 * 1024;

    public static IServiceCollection AddBackups(this IServiceCollection services)
    {
        services.AddSingleton<DatabaseTools>();
        services.AddSingleton<MaintenanceState>();
        services.AddSingleton<BackupService>();
        services.AddHostedService<BackupScheduler>();
        return services;
    }

    public static IEndpointRouteBuilder MapBackupEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(BackupApi.Backups, (HttpContext http, BackupService backups, DatabaseTools tools) =>
            Results.Ok(new BackupStatus(backups.List(), backups.GetSettings(), backups.Folder, tools.DumpTool,
                backups.NextDailyUtc(DateTime.Now), IsServerPc(http), backups.IsBusy)))
            .RequirePermission(Manage);

        app.MapPost(BackupApi.Backups, async (BackupService backups, IAuditLog audit, CancellationToken ct) =>
        {
            var result = await backups.CreateAsync(BackupKinds.Manual, ct).ConfigureAwait(false);
            if (result.Success)
            {
                await audit.WriteAsync("platform", "backup.created", result.Name, cancellationToken: ct).ConfigureAwait(false);
            }

            return Results.Ok(result);
        }).RequirePermission(Manage);

        app.MapPut(BackupApi.Settings, (BackupSettings settings, BackupService backups) =>
            Results.Ok(backups.SaveSettings(settings))).RequirePermission(Manage);

        app.MapGet(BackupApi.Backups + "/{name}/file", (string name, BackupService backups) =>
            backups.PathOf(name) is { } path
                ? Results.File(path, "application/zip", name, enableRangeProcessing: true)
                : Results.NotFound())
            .RequirePermission(Manage);

        app.MapPost(BackupApi.Upload, async (HttpContext http, BackupService backups, CancellationToken ct) =>
        {
            if (!IsServerPc(http))
            {
                return Results.Ok(BackupResult.Fail("backup.server_only", "Restore only on the server PC."));
            }

            if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = MaxUploadBytes;
            }

            return Results.Ok(await backups.SaveUploadAsync(http.Request.Body, ct).ConfigureAwait(false));
        }).RequirePermission(Manage);

        // Replacing all data: server PC only, and the admin confirms with their own PIN.
        app.MapPost(BackupApi.Backups + "/{name}/restore", async (
            string name, RestoreRequest request, HttpContext http, BackupService backups, LoginService login, IAuditLog audit, CancellationToken ct) =>
        {
            if (!IsServerPc(http))
            {
                return Results.Ok(BackupResult.Fail("backup.server_only", "Restore only on the server PC."));
            }

            if (PermissionEndpoints.CurrentUserId(http) is not { } user)
            {
                return Results.Unauthorized();
            }

            var pin = await login.ConfirmPinAsync(user, request.Pin, ct).ConfigureAwait(false);
            if (pin is not null)
            {
                return Results.Ok(BackupResult.Fail(pin, "Wrong PIN."));
            }

            var result = await backups.RestoreAsync(name, ct).ConfigureAwait(false);

            // Written after the restore, so it lands in the restored database (the old one is gone).
            await audit.WriteAsync("platform", result.Success ? "backup.restored" : "backup.restore_failed", name,
                result.Success ? null : new { result.ErrorCode, result.ErrorMessage }, cancellationToken: ct).ConfigureAwait(false);
            return Results.Ok(result);
        }).RequirePermission(Manage);

        return app;
    }

    private static bool IsServerPc(HttpContext http) => http.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip);
}
