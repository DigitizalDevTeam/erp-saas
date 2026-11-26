using ErpPos.Identity.Api;
using ErpPos.Identity.Domain;
using ErpPos.Platform.Contracts;
using ErpPos.Platform.Data;
using ErpPos.Platform.Data.Platform;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Platform.Hub;

/// <summary>Audit log search and the logged-in user's notifications.</summary>
internal static class PlatformEndpoints
{
    public static IEndpointRouteBuilder MapPlatformEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(PlatformApi.Audit, async (
                DateTime? fromUtc, DateTime? toUtc, Guid? userId, string? module, string? text, Guid? entityId, int? skip, int? take,
                AuditQuery audit, ErpPosDbContext db, CancellationToken ct) =>
            Results.Ok(await audit.SearchAsync(
                new AuditFilter(fromUtc, toUtc, userId, module, text, entityId, skip ?? 0, take ?? 100),
                async ids => await db.Set<User>().Where(u => ids.Contains(u.Id))
                    .ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct).ConfigureAwait(false),
                ct).ConfigureAwait(false)))
            .RequirePermission("audit.view");

        app.MapGet(PlatformApi.Notifications, async (int? take, HttpContext http, NotificationInbox inbox, CancellationToken ct) =>
            PermissionEndpoints.CurrentUserId(http) is { } user
                ? Results.Ok(await inbox.ListAsync(user, take ?? 50, ct).ConfigureAwait(false))
                : Results.Unauthorized());

        app.MapGet(PlatformApi.NotificationsUnread, async (HttpContext http, NotificationInbox inbox, CancellationToken ct) =>
            PermissionEndpoints.CurrentUserId(http) is { } user
                ? Results.Ok(new UnreadCount(await inbox.UnreadCountAsync(user, ct).ConfigureAwait(false)))
                : Results.Unauthorized());

        // {id} = a notification id, or "all".
        app.MapPost(PlatformApi.NotificationRead, async (string id, HttpContext http, NotificationInbox inbox, CancellationToken ct) =>
        {
            if (PermissionEndpoints.CurrentUserId(http) is not { } user)
            {
                return Results.Unauthorized();
            }

            Guid? one = id == "all" ? null : Guid.TryParse(id, out var g) ? g : Guid.Empty;
            await inbox.MarkReadAsync(user, one, ct).ConfigureAwait(false);
            return Results.Ok(new UnreadCount(await inbox.UnreadCountAsync(user, ct).ConfigureAwait(false)));
        });

        return app;
    }
}
