namespace PosPrinterAgent;

public partial class MainForm : Form
{
    private AgentConfig _config = AgentConfig.Load();
    private System.Windows.Forms.Timer? _pollTimer;
    private CancellationTokenSource? _loopCts;
    private bool _running;
    private bool _busy;
    private AgentUpdateInfo? _offeredUpdate;
    private DateTime _updateSnoozeUntil = DateTime.MinValue;
    private bool _updatePromptOpen;
    private bool _updating;
    private readonly ToolStripMenuItem _trayUpdateItem = new() { Visible = false };
    private bool _forceExit;
    private DateTime _lastPrinterSync = DateTime.MinValue;
    private DateTime _lastHeartbeat = DateTime.MinValue;
    // Results the server has not received yet (internet dropped): job id → (printed ok, error).
    private readonly Dictionary<long, (bool Ok, string? Error)> _pendingAcks = new();
    private ApiClient? _client;

    /// <summary>Jobs are polled every 2 s (that poll also keeps the agent Online in the ERP);
    /// the heartbeat, which carries the invoice template and logo hash, only this often.</summary>
    private static readonly TimeSpan HeartbeatEvery = TimeSpan.FromSeconds(15);

    private readonly TextBox _txtBaseUrl = new();
    private readonly ComboBox _cboBranch = new();
    private readonly Label _lblBranch = new();
    private readonly CheckBox _chkAutoStart = new();
    private readonly CheckBox _chkPrintAsImage = new();
    private readonly Button _btnConnect = new();
    private readonly bool _startInTray;
    private readonly Label _lblSlipLogo = new();
    private bool _loadingBranches;
    private bool _changingBranch;
    private string _appliedTemplate = "";
    private bool _logoErrorLogged;
    private readonly Button _btnStop = new();
    private readonly Button _btnExit = new();
    private readonly Label _lblStatus = new();
    private readonly Label _lblLastPoll = new();
    private readonly Label _lblPrinters = new();
    private readonly TextBox _txtLog = new();
    private readonly NotifyIcon _tray = new();

    public MainForm(bool startInTray = false)
    {
        _startInTray = startInTray;
        Text = "POS Printer Agent v" + ApiClient.AgentVersion;
        Width = 640;
        Height = 560;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;

        BuildUi();
        LoadConfigIntoUi();
        SetupTray();
        FormClosing += MainForm_FormClosing;
        Shown += async (_, _) => await OnShownAsync();
    }

    private void BuildUi()
    {
        var y = 16;
        Controls.Add(MakeLabel("ERP Base URL", 16, y));
        _txtBaseUrl.Left = 140;
        _txtBaseUrl.Top = y - 2;
        _txtBaseUrl.Width = 360;
        Controls.Add(_txtBaseUrl);

        _btnConnect.Text = "Connect";
        _btnConnect.Left = 510;
        _btnConnect.Top = y - 3;
        _btnConnect.Width = 90;
        _btnConnect.Click += async (_, _) => await ConnectAndStartAsync();
        Controls.Add(_btnConnect);
        y += 40;

        Controls.Add(MakeLabel("Branch", 16, y));
        _cboBranch.Left = 140;
        _cboBranch.Top = y - 2;
        _cboBranch.Width = 360;
        _cboBranch.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboBranch.DisplayMember = "Name";
        _cboBranch.ValueMember = "Id";
        _cboBranch.Enabled = false;
        _cboBranch.SelectedIndexChanged += async (_, _) => await OnBranchSelectionChangedAsync();
        Controls.Add(_cboBranch);
        y += 28;

        _lblBranch.AutoSize = false;
        _lblBranch.Left = 140;
        _lblBranch.Top = y;
        _lblBranch.Width = 460;
        _lblBranch.Height = 22;
        _lblBranch.Text = "Branch: not selected";
        Controls.Add(_lblBranch);
        y += 28;

        _chkAutoStart.Text = "Start with Windows";
        _chkAutoStart.Left = 140;
        _chkAutoStart.Top = y;
        _chkAutoStart.Width = 170;
        _chkAutoStart.CheckedChanged += (_, _) => ApplyAutoStartSetting();
        Controls.Add(_chkAutoStart);

        _chkPrintAsImage.Text = "Print as image (debug)";
        _chkPrintAsImage.Left = 320;
        _chkPrintAsImage.Top = y;
        _chkPrintAsImage.Width = 200;
        _chkPrintAsImage.CheckedChanged += (_, _) =>
        {
            _config.PrintAsImage = _chkPrintAsImage.Checked;
            _config.Save();
            Log(_config.PrintAsImage
                ? "Debug mode ON: print jobs are saved as images in " + AgentConfig.DebugImagesFolder
                : "Debug mode OFF: jobs print on the printer.");
        };
        Controls.Add(_chkPrintAsImage);
        y += 36;

        Controls.Add(MakeLabel("ERP slip logo", 16, y));
        _lblSlipLogo.AutoSize = false;
        _lblSlipLogo.Left = 140;
        _lblSlipLogo.Top = y;
        _lblSlipLogo.Width = 460;
        _lblSlipLogo.Height = 22;
        Controls.Add(_lblSlipLogo);
        RefreshSlipLogoUi();
        y += 40;

        _btnStop.Text = "Stop";
        _btnStop.Left = 140;
        _btnStop.Top = y;
        _btnStop.Width = 100;
        _btnStop.Enabled = false;
        _btnStop.Click += (_, _) => StopAgent();
        Controls.Add(_btnStop);

        _btnExit.Text = "Exit";
        _btnExit.Left = 250;
        _btnExit.Top = y;
        _btnExit.Width = 100;
        _btnExit.Click += (_, _) => ExitApplication();
        Controls.Add(_btnExit);
        y += 40;

        _lblStatus.AutoSize = false;
        _lblStatus.Left = 16;
        _lblStatus.Top = y;
        _lblStatus.Width = 580;
        _lblStatus.Height = 22;
        _lblStatus.Text = "Status: Offline";
        Controls.Add(_lblStatus);
        y += 24;

        _lblLastPoll.AutoSize = false;
        _lblLastPoll.Left = 16;
        _lblLastPoll.Top = y;
        _lblLastPoll.Width = 580;
        _lblLastPoll.Height = 22;
        _lblLastPoll.Text = "Last poll: —";
        Controls.Add(_lblLastPoll);
        y += 24;

        _lblPrinters.AutoSize = false;
        _lblPrinters.Left = 16;
        _lblPrinters.Top = y;
        _lblPrinters.Width = 580;
        _lblPrinters.Height = 22;
        _lblPrinters.Text = "Local printers: " + PrinterDiscovery.GetInstalledPrinters().Count;
        Controls.Add(_lblPrinters);
        y += 28;

        _txtLog.Left = 16;
        _txtLog.Top = y;
        _txtLog.Width = 590;
        _txtLog.Height = 180;
        _txtLog.Multiline = true;
        _txtLog.ScrollBars = ScrollBars.Vertical;
        _txtLog.ReadOnly = true;
        _txtLog.Font = new Font("Consolas", 9f);
        Controls.Add(_txtLog);
    }

    private void RefreshSlipLogoUi()
    {
        _lblSlipLogo.Text = SlipLogoStore.HasSlipLogo()
            ? "ERP logo: downloaded and saved on this PC"
            : "ERP logo: will download automatically when connected";
    }

    private static Label MakeLabel(string text, int x, int y)
    {
        return new Label
        {
            Text = text,
            Left = x,
            Top = y,
            AutoSize = true,
        };
    }

    private void SetupTray()
    {
        _tray.Text = "POS Printer Agent v" + ApiClient.AgentVersion;
        _tray.Icon = SystemIcons.Application;
        _tray.Visible = true;
        _tray.DoubleClick += (_, _) => ShowMainWindow();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => ShowMainWindow());
        _trayUpdateItem.Click += (_, _) => PromptUpdate(force: true);
        menu.Items.Add(_trayUpdateItem);
        menu.Items.Add("Exit", null, (_, _) => ExitApplication());
        _tray.ContextMenuStrip = menu;
    }

    private void ShowMainWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void LoadConfigIntoUi()
    {
        _txtBaseUrl.Text = _config.BaseUrl;
        _chkAutoStart.Checked = _config.AutoStartWithWindows;
        _chkPrintAsImage.Checked = _config.PrintAsImage;
        RefreshBranchLabel();
        RefreshSlipLogoUi();
    }

    private void RefreshBranchLabel()
    {
        if (_config.BranchId <= 0)
        {
            _lblBranch.Text = "Branch: not selected";
            return;
        }

        var name = (_cboBranch.SelectedItem as BranchDto)?.Name;
        _lblBranch.Text = string.IsNullOrWhiteSpace(name)
            ? $"Branch: #{_config.BranchId}"
            : $"Branch: {name}";
    }

    private void SaveUiSettings()
    {
        _config.BaseUrl = _txtBaseUrl.Text.Trim();
        if (!_loadingBranches && _cboBranch.SelectedItem is BranchDto selectedBranch && selectedBranch.Id > 0)
        {
            _config.BranchId = selectedBranch.Id;
        }
        _config.AutoStartWithWindows = _chkAutoStart.Checked;
        _config.PrintAsImage = _chkPrintAsImage.Checked;
        _config.PollIntervalMs = 2000;
        _config.Save();
    }

    private void ApplyAutoStartSetting()
    {
        _config.AutoStartWithWindows = _chkAutoStart.Checked;
        _config.Save();
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null)
            {
                return;
            }

            if (_chkAutoStart.Checked)
            {
                var exe = Environment.ProcessPath ?? Application.ExecutablePath;
                key.SetValue("PosPrinterAgent", $"\"{exe}\" --tray");
                Log("Auto-start with Windows: ON");
            }
            else
            {
                key.DeleteValue("PosPrinterAgent", throwOnMissingValue: false);
                Log("Auto-start with Windows: OFF");
            }
        }
        catch (Exception ex)
        {
            Log("Auto-start setting failed: " + ex.Message);
        }
    }

    private async Task ApplyHeartbeatAsync(ApiClient client, CancellationToken ct)
    {
        var info = await client.HeartbeatAsync(ct);
        _lastHeartbeat = DateTime.UtcNow;
        var template = (info.InvoiceTemplate ?? "elegant").Trim().ToLowerInvariant();
        if (template is not ("classic" or "compact"))
        {
            template = "elegant";
        }

        if (!string.Equals(_appliedTemplate, template, StringComparison.Ordinal))
        {
            _appliedTemplate = template;
            Log("Invoice template from ERP: " + template + ".");
        }

        HandleUpdateOffer(info.Update);

        try
        {
            if (string.IsNullOrWhiteSpace(info.LogoHash))
            {
                if (SlipLogoStore.HasSlipLogo() || !string.IsNullOrWhiteSpace(SlipLogoStore.ReadSavedHash()))
                {
                    SlipLogoStore.DeleteSlipLogo();
                    _logoErrorLogged = false;
                    RefreshSlipLogoUi();
                    Log("ERP logo is not set, so the saved local logo copy was cleared.");
                }
            }
            else if (await client.DownloadLogoIfChangedAsync(info.LogoHash, ct))
            {
                _logoErrorLogged = false;
                RefreshSlipLogoUi();
                Log("ERP logo downloaded and saved on this PC (" + SlipLogoStore.SlipLogoPath + ").");
            }
        }
        catch (Exception ex)
        {
            if (!_logoErrorLogged)
            {
                _logoErrorLogged = true;
                Log("Logo download failed: " + ex.Message);
            }
        }
    }

    private async Task OnShownAsync()
    {
        if (_startInTray)
        {
            Hide();
        }

        if (string.IsNullOrWhiteSpace(_config.BaseUrl))
        {
            return;
        }

        try
        {
            await ConnectAndStartAsync();
        }
        catch (Exception ex)
        {
            Log("Auto-start skipped: " + ex.Message);
        }
    }

    /// <summary>
    /// Save settings, load the ERP branches into the dropdown and start
    /// for the branch saved on this PC (or the branch selected here).
    /// </summary>
    private async Task ConnectAndStartAsync()
    {
        var baseUrl = _txtBaseUrl.Text.Trim();
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            MessageBox.Show(this, "Please enter the ERP Base URL.", "POS Printer Agent",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        SaveUiSettings();
        _btnConnect.Enabled = false;
        SetStatus("Loading branches…");

        try
        {
            var branches = await ApiClient.FetchBranchesAsync(baseUrl, CancellationToken.None);
            if (branches.Count == 0)
            {
                SetStatus("Offline — no branches found");
                Log("No branches returned by ERP.");
                MessageBox.Show(this, "No branches found. Check the ERP Base URL.", "POS Printer Agent",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            BindBranches(branches, _config.BranchId);

            if (_cboBranch.SelectedItem is not BranchDto selectedBranch)
            {
                RefreshBranchLabel();
                SetStatus("Select a branch");
                Log("Select a branch to start the Print Agent.");
                return;
            }

            _config.BranchId = selectedBranch.Id;
            _config.Save();
            RefreshBranchLabel();
            await StartAgentAsync();
        }
        catch (Exception ex)
        {
            SetStatus("Offline — connection failed");
            Log("Connect failed: " + ex.Message);
        }
        finally
        {
            _btnConnect.Enabled = true;
        }
    }

    private void BindBranches(List<BranchDto> branches, int preferredBranchId)
    {
        _loadingBranches = true;
        try
        {
            _cboBranch.DataSource = null;
            _cboBranch.DisplayMember = nameof(BranchDto.Name);
            _cboBranch.ValueMember = nameof(BranchDto.Id);
            _cboBranch.DataSource = branches;

            var preferred = branches.FirstOrDefault(b => b.Id == preferredBranchId);
            if (preferred != null)
            {
                _cboBranch.SelectedItem = preferred;
            }
            else
            {
                _cboBranch.SelectedIndex = -1;
            }
            _cboBranch.Enabled = true;
        }
        finally
        {
            _loadingBranches = false;
        }

        RefreshBranchLabel();
    }

    private async Task OnBranchSelectionChangedAsync()
    {
        if (_loadingBranches || _changingBranch)
        {
            return;
        }

        if (_cboBranch.SelectedItem is not BranchDto branch || branch.Id <= 0)
        {
            return;
        }

        if (_config.BranchId == branch.Id && _running)
        {
            return;
        }

        _changingBranch = true;
        try
        {
            _config.BranchId = branch.Id;
            _config.Save();
            RefreshBranchLabel();
            Log($"Branch selected on this PC: {branch.Name} (#{branch.Id}).");

            if (!string.IsNullOrWhiteSpace(_txtBaseUrl.Text))
            {
                if (_running)
                {
                    StopAgent(silent: true);
                }

                await StartAgentAsync();
            }
        }
        catch (Exception ex)
        {
            SetStatus("Offline — branch start failed");
            Log("Branch start failed: " + ex.Message);
        }
        finally
        {
            _changingBranch = false;
        }
    }

    private async Task StartAgentAsync()
    {
        if (_running)
        {
            StopAgent(silent: true);
        }

        _running = true;
        _btnStop.Enabled = true;
        _txtBaseUrl.Enabled = false;
        SetStatus("Online — starting…");

        _loopCts = new CancellationTokenSource();
        try
        {
            _client = new ApiClient(_config);
            await ApplyHeartbeatAsync(_client, _loopCts.Token);
            await SyncPrintersAsync(_client, _loopCts.Token);
            SetStatus("Online");
            Log($"Agent v{ApiClient.AgentVersion} connected to branch #{_config.BranchId}. Polling every 2s.");
        }
        catch (Exception ex)
        {
            Log("Start failed: " + ex.Message);
            SetStatus("Offline — start failed");
            StopAgent(silent: true);
            throw;
        }

        _pollTimer = new System.Windows.Forms.Timer
        {
            Interval = Math.Max(1000, _config.PollIntervalMs),
        };
        _pollTimer.Tick += async (_, _) => await PollOnceAsync();
        _pollTimer.Start();
    }

    private void StopAgent(bool silent = false)
    {
        _running = false;
        _pollTimer?.Stop();
        _pollTimer?.Dispose();
        _pollTimer = null;
        _loopCts?.Cancel();
        _loopCts?.Dispose();
        _loopCts = null;
        _client = null;

        _btnStop.Enabled = false;
        _txtBaseUrl.Enabled = true;
        _cboBranch.Enabled = _cboBranch.Items.Count > 0;
        SetStatus("Offline");
        if (!silent)
        {
            Log("Agent stopped.");
        }
    }

    // ---- Auto update (1.4.0+) --------------------------------------------------------------

    /// <summary>The ERP offers a newer agent in the heartbeat: show the tray item and ask (not more
    /// than once every 4 hours after "Later").</summary>
    private void HandleUpdateOffer(AgentUpdateInfo? update)
    {
        if (!AgentUpdater.IsValid(update) || !AgentUpdater.IsNewer(update!.Version, ApiClient.AgentVersion))
        {
            return;
        }

        var isNewOffer = _offeredUpdate?.Version != update.Version;
        _offeredUpdate = update;
        _trayUpdateItem.Text = "Install update v" + update.Version;
        _trayUpdateItem.Visible = true;
        if (isNewOffer)
        {
            Log($"Update available: v{update.Version} (this PC has v{ApiClient.AgentVersion}).");
        }

        if (!_updatePromptOpen && !_updating && DateTime.UtcNow >= _updateSnoozeUntil && IsHandleCreated)
        {
            // Never let the offer break the heartbeat (and so the agent start).
            try
            {
                BeginInvoke(new Action(() => PromptUpdate(force: false)));
            }
            catch (Exception ex)
            {
                Log("Update prompt skipped: " + ex.Message);
            }
        }
    }

    private void PromptUpdate(bool force)
    {
        var update = _offeredUpdate;
        if (update == null || _updating || _updatePromptOpen)
        {
            return;
        }
        if (!force && DateTime.UtcNow < _updateSnoozeUntil)
        {
            return;
        }

        _updatePromptOpen = true;
        try
        {
            _tray.ShowBalloonTip(5000, "POS Printer Agent", $"Update v{update.Version} is available.", ToolTipIcon.Info);
            using var owner = new Form { TopMost = true, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterScreen, Size = new Size(1, 1), Opacity = 0 };
            owner.Show();
            var answer = MessageBox.Show(owner,
                $"POS Printer Agent v{update.Version} is available (this PC has v{ApiClient.AgentVersion}).\n\n" +
                "Update now? The agent downloads it, waits until nothing is printing, installs it and starts again by itself. " +
                "Windows will ask you to allow the installation: click Yes.",
                "POS Printer Agent update", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (answer == DialogResult.Yes)
            {
                _ = StartUpdateAsync(update);
            }
            else
            {
                _updateSnoozeUntil = DateTime.UtcNow.AddHours(4);
                Log("Update postponed: asking again in 4 hours (or use the tray menu).");
            }
        }
        finally
        {
            _updatePromptOpen = false;
        }
    }

    private async Task StartUpdateAsync(AgentUpdateInfo update)
    {
        if (_updating)
        {
            return;
        }

        _updating = true;
        try
        {
            Log($"Downloading update v{update.Version}...");
            var progress = new Progress<int>(pct => SetStatus($"Online — downloading update {pct}%"));
            var msi = await AgentUpdater.DownloadAsync(update, progress, CancellationToken.None);
            Log("Update downloaded and checked. Waiting until nothing is printing...");

            // Do not cut a slip in the middle: wait for the current poll/print to finish (max 60 s).
            var waited = 0;
            while (_busy && waited < 60000)
            {
                await Task.Delay(500);
                waited += 500;
            }

            Log("Installing update v" + update.Version + ": the agent closes and starts again by itself.");
            AgentUpdater.InstallAndRestart(msi);
            ExitApplication();
        }
        catch (Exception ex)
        {
            _updating = false;
            _updateSnoozeUntil = DateTime.UtcNow.AddHours(1);
            SetStatus("Online");
            Log("Update failed: " + ex.Message);
            MessageBox.Show("The update could not be installed: " + ex.Message + "\n\nPrinting goes on with this version. It will try again later.",
                "POS Printer Agent update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ExitApplication()
    {
        _forceExit = true;
        StopAgent(silent: true);
        try
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        catch
        {
            // Ignore tray disposal errors during shutdown.
        }

        Application.Exit();
    }

    private async Task ReportResultAsync(ApiClient client, long jobId, bool ok, string? error, CancellationToken ct)
    {
        try
        {
            await client.AckAsync(jobId, ok, error, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || _running)
        {
            _pendingAcks[jobId] = (ok, error);
            Log($"Job #{jobId}: could not tell the server ({ex.Message}); will retry.");
        }
    }

    private async Task FlushPendingAcksAsync(ApiClient client, CancellationToken ct)
    {
        if (_pendingAcks.Count == 0)
        {
            return;
        }
        foreach (var (jobId, result) in _pendingAcks.ToList())
        {
            try
            {
                await client.AckAsync(jobId, result.Ok, result.Error, ct);
                _pendingAcks.Remove(jobId);
                Log($"Job #{jobId}: result sent to the server.");
            }
            catch (Exception ex)
            {
                if (ex is HttpRequestException hre && hre.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.UnprocessableEntity)
                {
                    _pendingAcks.Remove(jobId); // job gone on the server
                    continue;
                }
                return; // still offline: try again on the next poll
            }
        }
    }

    private async Task PollOnceAsync()
    {
        if (!_running || _busy)
        {
            return;
        }

        _busy = true;
        try
        {
            var client = _client;
            if (client == null)
            {
                return;
            }

            var ct = _loopCts?.Token ?? CancellationToken.None;

            // Results that did not reach the server earlier go first.
            await FlushPendingAcksAsync(client, ct);

            // Tickets first: heartbeat and printer sync come after printing,
            // so a slow internet request never holds up a ticket.
            var jobs = await client.ClaimJobsAsync(ct);
            _lblLastPoll.Text = "Last poll: " + DateTime.Now.ToString("HH:mm:ss") +
                                $" — {jobs.Count} job(s)";

            foreach (var job in jobs)
            {
                try
                {
                    if (_config.PrintAsImage)
                    {
                        var savedPath = SlipPrinter.SaveJobAsImage(job, AgentConfig.DebugImagesFolder);
                        await client.AckAsync(job.Id, true, "debug image: " + savedPath, ct);
                        Log($"Job #{job.Id} saved as image (debug): {savedPath}");
                        continue;
                    }

                    Log($"Printing job #{job.Id} ({job.Zone}) → {job.SystemPrinterName}");
                    SlipPrinter.PrintJob(job);
                }
                catch (Exception ex)
                {
                    Log($"Job #{job.Id} failed: {ex.Message}");
                    if (ex.Message.StartsWith("Printer not found on this PC", StringComparison.OrdinalIgnoreCase))
                    {
                        // Tell the ERP this PC's printers again on the next poll, so it
                        // sends jobs for this printer to the PC that has it.
                        _lastPrinterSync = DateTime.MinValue;
                    }
                    await ReportResultAsync(client, job.Id, false, ex.Message, ct);
                    continue;
                }

                // Printed: report "done". If the internet drops now, keep it and
                // retry; never report a printed ticket as failed (staff would print it again).
                await ReportResultAsync(client, job.Id, true, null, ct);
                Log($"Job #{job.Id} done.");
            }

            if (DateTime.UtcNow - _lastHeartbeat >= HeartbeatEvery)
            {
                await ApplyHeartbeatAsync(client, ct);
            }

            if ((DateTime.UtcNow - _lastPrinterSync).TotalMinutes >= 5)
            {
                await SyncPrintersAsync(client, ct);
            }

            SetStatus("Online");
        }
        catch (OperationCanceledException) when (!_running)
        {
            // Stopped while a request was in flight.
        }
        catch (Exception ex)
        {
            SetStatus("Online — poll error (retrying)");
            Log("Poll error: " + ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task SyncPrintersAsync(ApiClient client, CancellationToken ct)
    {
        var printers = PrinterDiscovery.GetInstalledPrinters();
        _lblPrinters.Text = "Local printers: " + printers.Count;
        await client.SyncPrintersAsync(printers, ct);
        _lastPrinterSync = DateTime.UtcNow;
        Log($"Synced {printers.Count} printer(s) to ERP.");
    }

    private void SetStatus(string text)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => _lblStatus.Text = "Status: " + text);
            return;
        }

        _lblStatus.Text = "Status: " + text;
    }

    private void Log(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        if (InvokeRequired)
        {
            BeginInvoke(() => AppendLog(line));
            return;
        }

        AppendLog(line);
    }

    private void AppendLog(string line)
    {
        _txtLog.AppendText(line);
        if (_txtLog.TextLength > 20000)
        {
            _txtLog.Text = _txtLog.Text[^12000..];
        }
    }

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        // Closing the window (X) keeps the agent alive in the tray.
        // Use Exit to permanently stop polling and terminate the process.
        if (!_forceExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(2000, "POS Printer Agent", "Still running in the tray.", ToolTipIcon.Info);
            return;
        }

        StopAgent(silent: true);
        try
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        catch
        {
            // Already disposed during ExitApplication.
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized)
        {
            Hide();
        }
    }
}
