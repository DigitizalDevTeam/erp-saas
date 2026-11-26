using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ErpPos.Platform.Contracts;

namespace ErpPos.Platform.Client;

/// <summary>A server found on the LAN, with the address it answered from.</summary>
public sealed record DiscoveredServer(ServerInfo Info, string AnsweredFrom)
{
    public Uri BaseUri => new($"https://{AnsweredFrom}:{Info.Port}");
}

/// <summary>
/// Finds ERPPOS servers on the LAN by UDP broadcast (PLAN §2.3 "Connect to a server").
/// Wi-Fi with client isolation can block broadcasts, so the UI always also offers
/// "Enter IP manually" (AUDIT I5).
/// </summary>
public interface IServerDiscovery
{
    Task<IReadOnlyList<DiscoveredServer>> FindServersAsync(TimeSpan listenFor, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IServerDiscovery"/>
public sealed class ServerDiscoveryClient : IServerDiscovery
{
    public async Task<IReadOnlyList<DiscoveredServer>> FindServersAsync(
        TimeSpan listenFor, CancellationToken cancellationToken = default)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));

        var request = Encoding.UTF8.GetBytes(Discovery.RequestMessage);
        await udp.SendAsync(request, new IPEndPoint(IPAddress.Broadcast, Discovery.Port), cancellationToken)
            .ConfigureAwait(false);

        var found = new Dictionary<Guid, DiscoveredServer>();
        using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        window.CancelAfter(listenFor);

        try
        {
            while (true)
            {
                var reply = await udp.ReceiveAsync(window.Token).ConfigureAwait(false);
                var info = TryParse(reply.Buffer);
                if (info is not null)
                {
                    // One entry per server ID, even if it answers on several network cards.
                    found.TryAdd(info.ServerId, new DiscoveredServer(info, reply.RemoteEndPoint.Address.ToString()));
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // listening window ended
        }

        return found.Values.OrderBy(s => s.Info.ServerName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static ServerInfo? TryParse(byte[] buffer)
    {
        try
        {
            return JsonSerializer.Deserialize<ServerInfo>(buffer, JsonOptions.Web);
        }
        catch (JsonException)
        {
            return null; // not a valid ERPPOS answer
        }
    }
}

internal static class JsonOptions
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
}
