using System.Security.Claims;
using ErpPos.Identity.Application;
using ErpPos.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Identity.Api;

public static class PermissionEndpoints
{
    /// <summary>Requires the "direct" level of a permission for this endpoint (server-side, AUDIT G7).</summary>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permissionCode)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireAuthorization();
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var userId = CurrentUserId(http);
            if (userId is null)
            {
                return Results.Unauthorized();
            }

            var permissions = http.RequestServices.GetRequiredService<PermissionService>();
            var mode = await permissions.GetModeAsync(userId.Value, permissionCode, http.RequestAborted).ConfigureAwait(false);
            return mode == PermissionMode.Direct ? await next(context).ConfigureAwait(false) : Results.Forbid();
        });
        return builder;
    }

    /// <summary>Requires the "direct" level of at least one of the permissions (e.g. stock viewers or cashiers).</summary>
    public static TBuilder RequireAnyPermission<TBuilder>(this TBuilder builder, params string[] permissionCodes)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireAuthorization();
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (CurrentUserId(http) is not { } userId)
            {
                return Results.Unauthorized();
            }

            var permissions = http.RequestServices.GetRequiredService<PermissionService>();
            foreach (var code in permissionCodes)
            {
                if (await permissions.GetModeAsync(userId, code, http.RequestAborted).ConfigureAwait(false) == PermissionMode.Direct)
                {
                    return await next(context).ConfigureAwait(false);
                }
            }

            return Results.Forbid();
        });
        return builder;
    }

    /// <summary>
    /// For sensitive actions (LOGIN-POS-SECURITY): allowed when the user has the permission directly,
    /// or "with approval" and the request carries a valid, unused approval for this action in the
    /// <see cref="ApprovalHeader"/> header (the approval is used up).
    /// </summary>
    public static TBuilder RequireAction<TBuilder>(this TBuilder builder, string actionCode)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireAuthorization();
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (CurrentUserId(http) is not { } userId)
            {
                return Results.Unauthorized();
            }

            Guid? approval = Guid.TryParse(http.Request.Headers[ApprovalHeader].ToString(), out var a) ? a : null;
            var permissions = http.RequestServices.GetRequiredService<PermissionService>();
            return await permissions.AuthorizeActionAsync(userId, actionCode, approval, http.RequestAborted).ConfigureAwait(false)
                ? await next(context).ConfigureAwait(false)
                : Results.Json(new { error = "approval.required", action = actionCode }, statusCode: StatusCodes.Status403Forbidden);
        });
        return builder;
    }

    /// <summary>Header that carries a manager approval for <see cref="RequireAction"/>.</summary>
    public const string ApprovalHeader = "X-Approval-Id";

    public static Guid? CurrentUserId(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        var sub = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? http.User.FindFirstValue("sub");
        return Guid.TryParse(sub, out var id) ? id : null;
    }

    public static IEndpointRouteBuilder MapPermissionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(PermissionRoutes.Catalogue, () => Results.Ok(PermissionService.Catalogue))
            .RequirePermission("roles.manage");

        app.MapGet("/api/v1/roles/{id:guid}/permissions", async (Guid id, PermissionService permissions, CancellationToken ct) =>
                Results.Ok(await permissions.GetRolePermissionsAsync(id, ct).ConfigureAwait(false)))
            .RequirePermission("roles.manage");

        app.MapPut("/api/v1/roles/{id:guid}/permissions", async (Guid id, SaveRolePermissionsRequest request, PermissionService permissions, CancellationToken ct) =>
                Results.Ok(await permissions.SaveRolePermissionsAsync(id, request.Permissions, ct).ConfigureAwait(false)))
            .RequirePermission("roles.manage");

        // Any logged-in user: who may approve this action, then the approval itself.
        app.MapGet(PermissionRoutes.Approvers, async (string action, PermissionService permissions, CancellationToken ct) =>
            Results.Ok(await permissions.ListApproversAsync(action, ct).ConfigureAwait(false)));

        app.MapPost(PermissionRoutes.Approvals, async (ApprovalRequest request, HttpContext http, PermissionService permissions, CancellationToken ct) =>
            Results.Ok(await permissions.ApproveAsync(request, CurrentUserId(http), ct).ConfigureAwait(false)));

        return app;
    }
}
