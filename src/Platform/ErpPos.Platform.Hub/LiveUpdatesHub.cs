using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ErpPos.Platform.Contracts;
using ErpPos.Platform.Data.Platform;
using Microsoft.AspNetCore.SignalR;

namespace ErpPos.Platform.Hub;

/// <summary>
/// SignalR hub for live screens (PLAN §3.2). Modules publish change notices through
/// <see cref="IHubContext{LiveUpdatesHub}"/>; clients refetch what they show.
/// Clients refetch everything after a reconnect, because missed messages are not replayed (AUDIT D25).
/// Each connection joins its user's group, so notifications reach every PC the user is logged in on.
/// </summary>
public sealed class LiveUpdatesHub : Microsoft.AspNetCore.SignalR.Hub
{
    public static string UserGroup(Guid userId) => "user:" + userId.ToString("N");

    public override async Task OnConnectedAsync()
    {
        var sub = Context.User?.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (Guid.TryParse(sub, out var userId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(userId)).ConfigureAwait(false);
        }

        await base.OnConnectedAsync().ConfigureAwait(false);
    }
}

/// <summary>Tells a user's PCs "a new notification arrived" (they then refetch the count and list).</summary>
internal sealed class SignalRLivePush(IHubContext<LiveUpdatesHub> hub) : ILivePush
{
    public Task NotifyUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default) =>
        hub.Clients.Groups(userIds.Select(LiveUpdatesHub.UserGroup).ToList())
            .SendAsync(LiveHub.NotificationEvent, cancellationToken);
}
