using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace ErpPos.ServerTray;

/// <summary>
/// Lives in the notification area (hidden icons). The icon colour shows the server state; a balloon
/// warns when the server stops; the menu starts, stops and restarts it and opens the Server Manager.
/// One copy per Windows user.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "WPF owns the Application lifetime; everything is disposed in OnExit.")]
public partial class App : Application
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "ErpPosServerTray";

    private readonly ServerMonitor _monitor = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private Mutex? _single;
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _status;
    private Forms.ToolStripMenuItem? _autoStart;
    private ManagerWindow? _manager;
    private ServerState? _lastState;
    private bool _checking;

    public ServerSnapshot? Last { get; private set; }

    public event EventHandler<ServerSnapshot>? Updated;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _single = new Mutex(true, @"Local\ErpPosServerTray", out var first);
        if (!first)
        {
            Shutdown(); // already in the tray
            return;
        }

        _status = new Forms.ToolStripMenuItem(Texts.AppName) { Enabled = false };
        _autoStart = new Forms.ToolStripMenuItem(Texts.T("AutoStart"), null, (_, _) => ToggleAutoStart()) { Checked = IsAutoStart };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(_status);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Texts.T("Open"), null, (_, _) => OpenManager());
        menu.Items.Add(Texts.T("Start"), null, async (_, _) => await RunAsync(ServerMonitor.Start).ConfigureAwait(true));
        menu.Items.Add(Texts.T("Stop"), null, async (_, _) => await StopAsync().ConfigureAwait(true));
        menu.Items.Add(Texts.T("Restart"), null, async (_, _) => await RunAsync(ServerMonitor.Restart).ConfigureAwait(true));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Texts.T("OpenApp"), null, (_, _) => OpenCashierApp());
        menu.Items.Add(_autoStart);
        menu.Items.Add(Texts.T("Exit"), null, (_, _) => Shutdown());

        _tray = new Forms.NotifyIcon
        {
            Icon = TrayIcons.For(ServerState.NotInstalled),
            Text = Texts.AppName,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, a) =>
        {
            if (a.Button == Forms.MouseButtons.Left)
            {
                OpenManager();
            }
        };

        _timer.Tick += async (_, _) => await CheckAsync().ConfigureAwait(true);
        _timer.Start();
        _ = CheckAsync();

        if (e.Args.Contains("--manager", StringComparer.OrdinalIgnoreCase))
        {
            OpenManager();
        }
    }

    public async Task CheckAsync()
    {
        if (_checking || _tray is null)
        {
            return;
        }

        _checking = true;
        try
        {
            var snap = await _monitor.CheckAsync().ConfigureAwait(true);
            Last = snap;
            _tray.Icon = TrayIcons.For(snap.State);
            var line = $"{Texts.T("Server")}: {Texts.StateText(snap.State)}";
            _status!.Text = line;
            var tip = $"{Texts.AppName}\n{line}";
            _tray.Text = tip.Length > 127 ? tip[..127] : tip;

            // Warn when it changes between running and stopped (not on the first look).
            if (_lastState is { } before && before != snap.State)
            {
                if (snap.State == ServerState.Stopped)
                {
                    _tray.ShowBalloonTip(5000, Texts.AppName, Texts.T("StoppedBalloon"), Forms.ToolTipIcon.Warning);
                }
                else if (snap.State == ServerState.Running && before is ServerState.Stopped or ServerState.Busy)
                {
                    _tray.ShowBalloonTip(3000, Texts.AppName, Texts.T("RunningBalloon"), Forms.ToolTipIcon.Info);
                }
            }

            _lastState = snap.State;
            Updated?.Invoke(this, snap);
        }
        finally
        {
            _checking = false;
        }
    }

    public async Task StopAsync()
    {
        var answer = MessageBox.Show(Texts.T("ConfirmStop"), Texts.AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Yes)
        {
            await RunAsync(ServerMonitor.Stop).ConfigureAwait(true);
        }
    }

    public async Task RunAsync(Func<bool> action)
    {
        var ok = await Task.Run(action).ConfigureAwait(true);
        if (!ok)
        {
            _tray?.ShowBalloonTip(4000, Texts.AppName, Texts.T("ActionFailed"), Forms.ToolTipIcon.Error);
        }

        await CheckAsync().ConfigureAwait(true);
    }

    public void OpenManager()
    {
        if (_manager is null)
        {
            _manager = new ManagerWindow(this);
            _manager.Closed += (_, _) => _manager = null;
            _manager.Show();
        }

        if (_manager.WindowState == WindowState.Minimized)
        {
            _manager.WindowState = WindowState.Normal;
        }

        _manager.Activate();
    }

    /// <summary>The installed cashier app sits next to this program's folder (…\ERPPOS\app).</summary>
    private static void OpenCashierApp()
    {
        var exe = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "app", "ErpPos.Desktop.exe"));
        if (!File.Exists(exe))
        {
            exe = Path.Combine(AppContext.BaseDirectory, "ErpPos.Desktop.exe");
        }

        if (File.Exists(exe))
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true })?.Dispose();
        }
    }

    private static bool IsAutoStart
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }
    }

    private void ToggleAutoStart()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (IsAutoStart)
        {
            key.DeleteValue(RunValue, throwOnMissingValue: false);
        }
        else
        {
            key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
        }

        _autoStart!.Checked = IsAutoStart;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _timer.Stop();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }

        _monitor.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }
}
