using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ErpPos.Identity.Application;
using ErpPos.Identity.Contracts;
using ErpPos.Platform.Contracts;
using ErpPos.SharedKernel;

namespace ErpPos.Platform.Hub.Auth;

/// <summary>
/// Every request must come from a paired PC (valid X-Device-Id + X-Device-Key), except the few
/// endpoints needed before pairing. So an unpaired PC on the network can't even see user names.
/// </summary>
public sealed class DeviceGate(RequestDelegate next)
{
    private static readonly string[] OpenPaths =
    [
        ApiRoutes.Health,
        ApiRoutes.ServerInfo,
        IdentityRoutes.SetupStatus,
        IdentityRoutes.Setup,
        CloudRoutes.Setup,
        DeviceRoutes.Pair,
        DeviceRoutes.PairLocal,
    ];

    public async Task InvokeAsync(HttpContext context, DeviceService devices, HttpCurrentActor actor)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        if (OpenPaths.Any(p => path.Equals(p, StringComparison.OrdinalIgnoreCase)))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var idText = context.Request.Headers[DeviceRoutes.DeviceIdHeader].ToString();
        var key = context.Request.Headers[DeviceRoutes.DeviceKeyHeader].ToString();

        // SignalR's browser-style clients can't always send headers; allow them as query values too.
        if (string.IsNullOrEmpty(idText) && path.StartsWith(LiveHub.Path, StringComparison.OrdinalIgnoreCase))
        {
            idText = context.Request.Query["device_id"].ToString();
            key = context.Request.Query["device_key"].ToString();
        }

        if (!Guid.TryParse(idText, out var deviceId) || !await devices.IsValidAsync(deviceId, key, context.RequestAborted).ConfigureAwait(false))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "device.not_paired" }, context.RequestAborted).ConfigureAwait(false);
            return;
        }

        actor.DeviceId = deviceId;
        await next(context).ConfigureAwait(false);
    }
}

/// <summary>The acting user (from the login token) and device (from the device key) of the current request.</summary>
public sealed class HttpCurrentActor(IHttpContextAccessor http) : ICurrentActor
{
    public Guid? UserId =>
        Guid.TryParse(
            http.HttpContext?.User.FindFirstValue(JwtRegisteredClaimNames.Sub)
            ?? http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? id
            : null;

    public Guid? DeviceId { get; set; }
}
