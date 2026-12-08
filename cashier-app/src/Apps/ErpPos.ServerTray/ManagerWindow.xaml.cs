using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.ServiceProcess;
using System.Windows;
using System.Windows.Media;

namespace ErpPos.ServerTray;

/// <summary>Server Manager: status of the server and database services, the API, addresses for other PCs; start / stop / restart.</summary>
public partial class ManagerWindow : Window
{
    private readonly App _app;

    public ManagerWindow(App app)
    {
        _app = app;
        InitializeComponent();

        Title = $"{Texts.AppName} · {Texts.T("Manager")}";
        TitleText.Text = $"{Texts.AppName} · {Texts.T("Server")}";
        LServer.Text = Texts.T("ServerService");
        LDatabase.Text = Texts.T("DatabaseService");
        LApi.Text = Texts.T("Api");
        LName.Text = Texts.T("Name");
        LVersion.Text = Texts.T("Version");
        LPort.Text = Texts.T("Port");
        LAddresses.Text = Texts.T("Addresses");
        LSince.Text = Texts.T("Since");
        StartButton.Content = Texts.T("Start");
        StopButton.Content = Texts.T("Stop");
        RestartButton.Content = Texts.T("Restart");
        RefreshButton.Content = Texts.T("Refresh");
        LogsButton.Content = Texts.T("Logs");
        DataButton.Content = Texts.T("Data");

        _app.Updated += OnUpdated;
        Closed += (_, _) => _app.Updated -= OnUpdated;
        if (_app.Last is { } last)
        {
            Show(last);
        }
    }

    private void OnUpdated(object? sender, ServerSnapshot snap) => Show(snap);

    private void Show(ServerSnapshot s)
    {
        StateText.Text = Texts.StateText(s.State);
        StateDot.Fill = new SolidColorBrush(s.State switch
        {
            ServerState.Running => Color.FromRgb(22, 163, 74),
            ServerState.Busy => Color.FromRgb(217, 119, 6),
            ServerState.Stopped => Color.FromRgb(220, 38, 38),
            _ => Color.FromRgb(120, 120, 120),
        });

        VServer.Text = Service(s.HubService);
        VDatabase.Text = Service(s.DatabaseService);
        VApi.Text = s.ApiAnswers
            ? $"{Texts.T("Yes")} ({s.ApiMilliseconds} {Texts.T("Ms")})"
            : Texts.T("NotAnswering");
        VName.Text = s.Info?.ServerName ?? "—";
        VVersion.Text = s.Info is { } i ? $"{i.AppVersion} (API {i.ApiVersion})" : "—";
        VPort.Text = (s.Info?.Port ?? ServerMonitor.Port).ToString(CultureInfo.InvariantCulture);
        VAddresses.Text = s.Info is { Addresses.Count: > 0 } info
            ? string.Join(Environment.NewLine, info.Addresses.Select(a => $"{a}:{info.Port}"))
            : "—";
        VSince.Text = s.RunningSince?.ToString("g", CultureInfo.CurrentCulture) ?? "—";

        var service = s.HubService is not null;
        StartButton.IsEnabled = service && s.State is ServerState.Stopped;
        StopButton.IsEnabled = service && s.State is ServerState.Running or ServerState.Busy;
        RestartButton.IsEnabled = service && s.State is not ServerState.NotInstalled;
        HintText.Text = s.IsDevelopmentServer ? Texts.T("DevServer")
            : !service ? Texts.T("NotInstalledHint")
            : Texts.T("AdminHint");
    }

    private static string Service(ServiceControllerStatus? status) => status switch
    {
        null => "—",
        ServiceControllerStatus.Running => Texts.T("Running"),
        ServiceControllerStatus.Stopped => Texts.T("Stopped"),
        _ => Texts.T("Busy"),
    };

    private async void OnStart(object sender, RoutedEventArgs e) => await _app.RunAsync(ServerMonitor.Start).ConfigureAwait(true);

    private async void OnStop(object sender, RoutedEventArgs e) => await _app.StopAsync().ConfigureAwait(true);

    private async void OnRestart(object sender, RoutedEventArgs e) => await _app.RunAsync(ServerMonitor.Restart).ConfigureAwait(true);

    private async void OnRefresh(object sender, RoutedEventArgs e) => await _app.CheckAsync().ConfigureAwait(true);

    private void OnLogs(object sender, RoutedEventArgs e) => OpenFolder(ServerMonitor.LogsFolder);

    private void OnData(object sender, RoutedEventArgs e) => OpenFolder(ServerMonitor.DataFolder);

    private static void OpenFolder(string path)
    {
        if (Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true })?.Dispose();
        }
    }
}
