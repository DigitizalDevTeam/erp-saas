namespace ErpPos.Platform.Contracts;

/// <summary>
/// LAN discovery (PLAN §2.3): a PC broadcasts <see cref="RequestMessage"/> on UDP
/// <see cref="Port"/>; every server on the network answers with a JSON
/// <see cref="ServerInfo"/>. No IP needs to be typed.
/// </summary>
public static class Discovery
{
    public const int Port = 47800;

    /// <summary>Versioned, so a newer protocol can coexist with older servers.</summary>
    public const string RequestMessage = "ERPPOS-DISCOVER-V1";

    public const int DefaultHubPort = 5080;
}

/// <summary>Names shared by the Hub and clients for live updates (SignalR).</summary>
public static class LiveHub
{
    public const string Path = "/hubs/live";

    /// <summary>Server → client: "something of this kind changed, refetch if you show it".</summary>
    public const string ChangedEvent = "Changed";

    /// <summary>Server → client: "you have a new notification" (refetch the unread count / list).</summary>
    public const string NotificationEvent = "Notification";
}

/// <summary>Payload of <see cref="LiveHub.ChangedEvent"/>.</summary>
/// <param name="Topic">e.g. "settings.branch", "inventory.stock", "restaurant.table".</param>
/// <param name="EntityId">The changed record, when there is one.</param>
public sealed record ChangeNotice(string Topic, Guid? EntityId, DateTimeOffset AtUtc);
