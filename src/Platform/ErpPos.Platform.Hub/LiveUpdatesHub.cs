using Microsoft.AspNetCore.SignalR;

namespace ErpPos.Platform.Hub;

/// <summary>
/// SignalR hub for live screens (PLAN §3.2). Modules publish change notices through
/// <see cref="IHubContext{LiveUpdatesHub}"/>; clients refetch what they show.
/// Clients refetch everything after a reconnect, because missed messages are not replayed (AUDIT D25).
/// </summary>
public sealed class LiveUpdatesHub : Microsoft.AspNetCore.SignalR.Hub
{
}
