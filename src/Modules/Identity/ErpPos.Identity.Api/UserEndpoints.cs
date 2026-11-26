using System.Security.Claims;
using ErpPos.Identity.Application;
using ErpPos.Identity.Contracts;
using ErpPos.Identity.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Identity.Api;

public static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup(string.Empty).RequirePermission("users.manage");

        admin.MapGet(UserRoutes.Roles, async (UserAdminService users, CancellationToken ct) =>
            Results.Ok(await users.ListRolesAsync(ct).ConfigureAwait(false)));

        admin.MapGet(UserRoutes.Users, async (UserAdminService users, CancellationToken ct) =>
            Results.Ok(await users.ListUsersAsync(ct).ConfigureAwait(false)));

        admin.MapPost(UserRoutes.Users, async (SaveUserRequest request, UserAdminService users, CancellationToken ct) =>
            Results.Ok(await users.CreateAsync(request, ct).ConfigureAwait(false)));

        admin.MapPut(UserRoutes.Users + "/{id:guid}", async (Guid id, SaveUserRequest request, UserAdminService users, CancellationToken ct) =>
            Results.Ok(await users.UpdateAsync(id, request, ct).ConfigureAwait(false)));

        admin.MapPost(UserRoutes.Users + "/{id:guid}/reset-pin", async (Guid id, ResetPinRequest request, UserAdminService users, CancellationToken ct) =>
            Results.Ok(await users.ResetPinAsync(id, request.TemporaryPin, ct).ConfigureAwait(false)));

        admin.MapPost(UserRoutes.Users + "/{id:guid}/unlock", async (Guid id, UserAdminService users, CancellationToken ct) =>
            Results.Ok(await users.UnlockAsync(id, ct).ConfigureAwait(false)));

        // Any logged-in user: change their own PIN.
        app.MapPost(UserRoutes.ChangeOwnPin, async (ChangePinRequest request, HttpContext http, UserAdminService users, CancellationToken ct) =>
        {
            var sub = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? http.User.FindFirstValue("sub");
            return Guid.TryParse(sub, out var userId)
                ? Results.Ok(await users.ChangeOwnPinAsync(userId, request.NewPin, ct).ConfigureAwait(false))
                : Results.Unauthorized();
        });

        // Any logged-in user: their app language (the language button saves it, so the next login keeps it).
        app.MapPut(UserRoutes.OwnLanguage, async (ChangeLanguageRequest request, HttpContext http, UserAdminService users, CancellationToken ct) =>
        {
            var sub = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? http.User.FindFirstValue("sub");
            return Guid.TryParse(sub, out var userId)
                ? Results.Ok(await users.SetOwnLanguageAsync(userId, request.Language, ct).ConfigureAwait(false))
                : Results.Unauthorized();
        });

        // Paired PC, not logged in (that is the point): admin recovery with the recovery key.
        app.MapPost(UserRoutes.RecoverAdmin, async (RecoverAdminRequest request, UserAdminService users, CancellationToken ct) =>
                Results.Ok(await users.RecoverAdminAsync(request, ct).ConfigureAwait(false)))
            .AllowAnonymous();

        return app;
    }
}
