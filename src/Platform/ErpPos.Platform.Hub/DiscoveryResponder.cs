using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ErpPos.Platform.Contracts;

namespace ErpPos.Platform.Hub;

/// <summary>
/// Answers LAN discovery broadcasts (UDP 47800) with this server's <see cref="ServerInfo"/>,
/// so PCs choosing "Connect to a server on the network" find it without typing an IP.
/// </summary>
public sealed partial class DiscoveryResponder(ServerInfoProvider serverInfo, ILogger<DiscoveryResponder> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, Discovery.Port));
        LogListening(logger, Discovery.Port);

        while (!stoppingToken.IsCancellationRequested)
        {
            UdpReceiveResult request;
            try
            {
                request = await udp.ReceiveAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException ex)
            {
                LogReceiveFailed(logger, ex);
                continue;
            }

            if (Encoding.UTF8.GetString(request.Buffer) != Discovery.RequestMessage)
            {
                continue; // not ours
            }

            var reply = JsonSerializer.SerializeToUtf8Bytes(serverInfo.Current());
            await udp.SendAsync(reply, request.RemoteEndPoint, stoppingToken).ConfigureAwait(false);
            LogAnswered(logger, request.RemoteEndPoint);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Discovery: listening on UDP {Port}")]
    private static partial void LogListening(ILogger logger, int port);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Discovery: receive failed")]
    private static partial void LogReceiveFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Discovery: answered {Client}")]
    private static partial void LogAnswered(ILogger logger, IPEndPoint client);
}
