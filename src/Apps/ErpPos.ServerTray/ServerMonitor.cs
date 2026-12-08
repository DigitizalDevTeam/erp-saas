using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.ServiceProcess;
using ErpPos.Platform.Client;
using ErpPos.Platform.Contracts;

namespace ErpPos.ServerTray;

/// <summary>Overall state shown by the tray icon colour.</summary>
public enum ServerState
{
    /// <summary>Service running and the API answers.</summary>
    Running,

    /// <summary>Service starting or stopping, or running but the API doesn't answer yet.</summary>
    Busy,

    Stopped,

    /// <summary>No Windows service on this PC, and nothing answers on the port.</summary>
    NotInstalled,
}

/// <summary>One look at the server: the two Windows services and the API.</summary>
public sealed record ServerSnapshot(
    ServerState State,
    ServiceControllerStatus? HubService,
    ServiceControllerStatus? DatabaseService,
    bool ApiAnswers,
    long? ApiMilliseconds,
    ServerInfo? Info,
    DateTimeOffset? RunningSince,
    bool IsDevelopmentServer);

/// <summary>
/// Watches the server on this PC every few seconds: the services "ErpPosHub" and "ErpPosMariaDB"
/// (installed by ErpPos.ServerSetup) and the API health on 127.0.0.1. Start / stop / restart need an
/// administrator, so they run elevated (Windows asks once per action).
/// </summary>
public sealed class ServerMonitor : IDisposable
{
    public const string HubServiceName = "ErpPosHub";
    public const string DatabaseServiceName = "ErpPosMariaDB";

    private readonly HttpClient _http;
    private readonly HubApiClient _hub;
    private DateTimeOffset? _runningSince;

    public ServerMonitor()
    {
        // Only "is it running" on this PC: any certificate (the PCs pin it, not the tray).
        _http = new HttpClient(new PinnedServer(() => null).CreateHandler()) { Timeout = TimeSpan.FromSeconds(3) };
        _hub = new HubApiClient(_http);
    }

    /// <summary>ERPPOS_HUB_PORT (development) or the default port.</summary>
    public static int Port =>
        int.TryParse(Environment.GetEnvironmentVariable("ERPPOS_HUB_PORT"), out var port) && port > 0 ? port : Discovery.DefaultHubPort;

    public static Uri BaseUri => new($"https://127.0.0.1:{Port}");

    public static string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ErpPos");

    public static string LogsFolder => Path.Combine(DataFolder, "logs");

    public async Task<ServerSnapshot> CheckAsync(CancellationToken ct = default)
    {
        var hub = ServiceStatus(HubServiceName);
        var db = ServiceStatus(DatabaseServiceName);

        var watch = Stopwatch.StartNew();
        var answers = false;
        try
        {
            using var response = await _http.GetAsync(new Uri(BaseUri, ApiRoutes.Health), ct).ConfigureAwait(false);
            answers = response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
        }

        watch.Stop();
        var info = answers ? await _hub.GetServerInfoAsync(BaseUri, ct).ConfigureAwait(false) : null;

        var state = (hub, answers) switch
        {
            (ServiceControllerStatus.Running, true) => ServerState.Running,
            (null, true) => ServerState.Running, // development server (console), not a service
            (ServiceControllerStatus.StartPending or ServiceControllerStatus.StopPending or ServiceControllerStatus.ContinuePending
                or ServiceControllerStatus.PausePending, _) => ServerState.Busy,
            (ServiceControllerStatus.Running, false) => ServerState.Busy,
            (null, false) => ServerState.NotInstalled,
            _ => ServerState.Stopped,
        };

        if (state == ServerState.Running)
        {
            _runningSince ??= DateTimeOffset.Now;
        }
        else
        {
            _runningSince = null;
        }

        return new ServerSnapshot(state, hub, db, answers, answers ? watch.ElapsedMilliseconds : null, info, _runningSince, hub is null && answers);
    }

    /// <summary>Starts the database, then the server.</summary>
    public static bool Start() =>
        RunElevated($"Start-Service {DatabaseServiceName}; Start-Service {HubServiceName}");

    public static bool Stop() =>
        RunElevated($"Stop-Service {HubServiceName}");

    /// <summary>Makes sure the database runs, then restarts the server.</summary>
    public static bool Restart() =>
        RunElevated($"Start-Service {DatabaseServiceName}; Restart-Service {HubServiceName}");

    public static bool IsServiceInstalled => ServiceStatus(HubServiceName) is not null;

    private static ServiceControllerStatus? ServiceStatus(string name)
    {
        try
        {
            using var service = new ServiceController(name);
            return service.Status;
        }
        catch (InvalidOperationException)
        {
            return null; // not installed
        }
    }

    /// <summary>Runs PowerShell as administrator (UAC prompt); false when the user says no.</summary>
    private static bool RunElevated(string command)
    {
        var start = new ProcessStartInfo("powershell.exe", $"-NoProfile -WindowStyle Hidden -Command \"{command}\"")
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        try
        {
            using var process = Process.Start(start);
            process?.WaitForExit(60_000);
            return process is { HasExited: true, ExitCode: 0 };
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // UAC cancelled
        }
    }

    public void Dispose() => _http.Dispose();
}
