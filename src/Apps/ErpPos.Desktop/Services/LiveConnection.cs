using System.Net.Http;
using System.Windows;
using ErpPos.Identity.Contracts;
using ErpPos.Platform.Contracts;
using Microsoft.AspNetCore.SignalR.Client;

namespace ErpPos.Desktop.Services;

/// <summary>
/// The PC's live link to the Hub (SignalR) while a user is logged in. Today it carries "new
/// notification"; modules add live screens on the same connection. After a reconnect the app
/// refetches, because missed messages are not replayed (AUDIT D25).
/// </summary>
public sealed class LiveConnection(IdentityApi api, ErpPos.Platform.Client.PinnedServer pin) : IAsyncDisposable
{
    private HubConnection? _connection;

    /// <summary>Raised on the UI thread when a notification arrives or after a reconnect.</summary>
    public event EventHandler? NotificationsChanged;

    /// <summary>Raised on the UI thread with the topic of a change notice, e.g. <see cref="CloudRoutes.CatalogTopic"/>.</summary>
    public event EventHandler<string>? Changed;

    private string? _token;

    /// <summary>Starts the link if it isn't running for the signed-in user (the POS opens without the back office).</summary>
    public async Task EnsureStartedAsync()
    {
        if (_connection is not null && _token == api.Token)
        {
            return;
        }

        await StartAsync().ConfigureAwait(true);
    }

    public async Task StartAsync()
    {
        await StopAsync().ConfigureAwait(true);
        if (api.Token is null)
        {
            return;
        }

        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(api.ServerUri, LiveHub.Path), options =>
            {
                options.AccessTokenProvider = () => Task.FromResult<string?>(api.Token);

                // Same pinned HTTPS as the API: negotiate over HttpClient, then the WebSocket.
                options.HttpMessageHandlerFactory = _ => pin.CreateHandler();
                options.WebSocketConfiguration = socket => socket.RemoteCertificateValidationCallback = pin.Validate;
                if (api.DeviceCredentials is { } device)
                {
                    options.Headers[DeviceRoutes.DeviceIdHeader] = device.Id;
                    options.Headers[DeviceRoutes.DeviceKeyHeader] = device.Key;
                }
            })
            .WithAutomaticReconnect([TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)])
            .Build();
        connection.On(LiveHub.NotificationEvent, Raise);
        connection.On<ChangeNotice>(LiveHub.ChangedEvent, notice =>
            Application.Current?.Dispatcher.BeginInvoke(() => Changed?.Invoke(this, notice.Topic)));
        connection.Reconnected += _ =>
        {
            Raise();
            return Task.CompletedTask;
        };

        _connection = connection;
        _token = api.Token;
        try
        {
            await connection.StartAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            // Server not reachable now: the shell's status shows it; notifications refresh on the next start.
        }
    }

    public async Task StopAsync()
    {
        if (_connection is { } connection)
        {
            _connection = null;
            await connection.DisposeAsync().ConfigureAwait(true);
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private void Raise() =>
        Application.Current?.Dispatcher.BeginInvoke(() => NotificationsChanged?.Invoke(this, EventArgs.Empty));
}
