using System.Net;
using ErpPos.Identity.Application;
using ErpPos.Identity.Contracts;
using ErpPos.Identity.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ErpPos.Identity.Api;

public static class DeviceEndpoints
{
    public static IEndpointRouteBuilder MapDeviceEndpoints(this IEndpointRouteBuilder app)
    {
        // Admin on any paired PC (normally the server): show a code on the connection card.
        app.MapPost(DeviceRoutes.PairingCode, (DeviceService devices) => Results.Ok(devices.CreatePairingCode()))
            .RequireAuthorization(p => p.RequireRole(SystemRoles.Admin));

        // A new PC enters the code once. No login and no device key yet — the code is the proof.
        app.MapPost(DeviceRoutes.Pair, async (PairRequest request, DeviceService devices, CancellationToken ct) =>
                Results.Ok(await devices.PairAsync(request, ct).ConfigureAwait(false)))
            .AllowAnonymous();

        // The server PC's own app: allowed only from the same machine.
        app.MapPost(DeviceRoutes.PairLocal, async (PairLocalRequest request, HttpContext http, DeviceService devices, CancellationToken ct) =>
            {
                if (http.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip))
                {
                    return Results.Json(new PairResult(false, null, null, "pair.local_only"), statusCode: StatusCodes.Status403Forbidden);
                }

                return Results.Ok(await devices.PairLocalAsync(request, ct).ConfigureAwait(false));
            })
            .AllowAnonymous();

        app.MapGet(DeviceRoutes.List, async (DeviceService devices, CancellationToken ct) =>
                Results.Ok(await devices.ListAsync(ct).ConfigureAwait(false)))
            .RequireAuthorization(p => p.RequireRole(SystemRoles.Admin));

        app.MapPost(DeviceRoutes.List + "/{id:guid}/revoke", async (Guid id, DeviceService devices, CancellationToken ct) =>
                await devices.RevokeAsync(id, ct).ConfigureAwait(false) ? Results.NoContent() : Results.NotFound())
            .RequireAuthorization(p => p.RequireRole(SystemRoles.Admin));

        return app;
    }
}
