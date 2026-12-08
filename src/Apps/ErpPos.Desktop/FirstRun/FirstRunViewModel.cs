using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Login;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Setup;
using ErpPos.Desktop.Shell;
using ErpPos.Platform.Client;

namespace ErpPos.Desktop.FirstRun;

public enum PcRole
{
    None,
    Server,
    Client,
    Standalone,
}

/// <summary>First-run wizard, step 1: choose this PC's role (PLAN §2.3).</summary>
public sealed partial class FirstRunViewModel(
    IServerDiscovery discovery,
    HubApiClient hubApi,
    DeviceConfigStore config,
    IdentityApi identity,
    ShellViewModel shell) : ObservableObject
{
    public ObservableCollection<DiscoveredServer> Servers { get; } = [];

    public IReadOnlyList<AppLanguage> Languages { get; } = LocalizationManager.Supported;

    [ObservableProperty]
    public partial AppLanguage SelectedLanguage { get; set; } =
        LocalizationManager.Supported.FirstOrDefault(
            l => l.Code == LocalizationManager.Instance.Culture.TwoLetterISOLanguageName)
        ?? LocalizationManager.Supported[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsClient))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial PcRole Role { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial DiscoveredServer? SelectedServer { get; set; }

    [ObservableProperty]
    public partial bool IsSearching { get; set; }

    [ObservableProperty]
    public partial bool NoServersFound { get; set; }

    [ObservableProperty]
    public partial string ManualAddress { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ManualError { get; set; }

    public bool IsClient => Role == PcRole.Client;

    partial void OnSelectedLanguageChanged(AppLanguage value) =>
        LocalizationManager.Instance.SetLanguage(value.Code);

    partial void OnRoleChanged(PcRole value)
    {
        if (value == PcRole.Client && Servers.Count == 0 && !IsSearching)
        {
            SearchCommand.Execute(null);
        }
    }

    [RelayCommand]
    private void ChooseRole(PcRole role) => Role = role;

    [RelayCommand]
    private async Task SearchAsync()
    {
        IsSearching = true;
        NoServersFound = false;
        Servers.Clear();
        try
        {
            foreach (var server in await discovery.FindServersAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(true))
            {
                Servers.Add(server);
            }
        }
        finally
        {
            IsSearching = false;
            NoServersFound = Servers.Count == 0;
            SelectedServer ??= Servers.FirstOrDefault();
        }
    }

    [RelayCommand]
    private async Task CheckManualAsync()
    {
        ManualError = null;
        var text = ManualAddress.Trim();
        if (text.Length == 0)
        {
            return;
        }

        if (!text.Contains(':', StringComparison.Ordinal))
        {
            text += ":" + Platform.Contracts.Discovery.DefaultHubPort;
        }

        if (!Uri.TryCreate("https://" + text, UriKind.Absolute, out var uri))
        {
            ManualError = LocalizationManager.Instance["Servers_ManualNotFound"];
            return;
        }

        var info = await hubApi.GetServerInfoAsync(uri).ConfigureAwait(true);
        if (info is null)
        {
            ManualError = LocalizationManager.Instance["Servers_ManualNotFound"];
            return;
        }

        var found = new DiscoveredServer(info, uri.Host);
        if (Servers.All(s => s.Info.ServerId != info.ServerId))
        {
            Servers.Add(found);
        }

        SelectedServer = Servers.First(s => s.Info.ServerId == info.ServerId);
        NoServersFound = false;
    }

    /// <summary>Port of the Hub on this PC. ERPPOS_HUB_PORT (development only) lets a dev Hub run beside an installed one.</summary>
    private static int LocalHubPort =>
        int.TryParse(Environment.GetEnvironmentVariable("ERPPOS_HUB_PORT"), out var port) && port > 0
            ? port
            : Platform.Contracts.Discovery.DefaultHubPort;

    private bool CanGoNext() => Role switch
    {
        PcRole.Server or PcRole.Standalone => true,
        PcRole.Client => SelectedServer is not null,
        _ => false,
    };

    [ObservableProperty]
    public partial string? NextError { get; set; }

    /// <summary>Shown while the server is being set up on this PC.</summary>
    [ObservableProperty]
    public partial string? SetupProgress { get; set; }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        NextError = null;

        // Server / standalone: the Hub runs on this PC. (The installer installs and starts it as a
        // Windows service; in development it is started by hand.) Client: the server picked above.
        var address = Role == PcRole.Client
            ? SelectedServer!.BaseUri.ToString()
            : $"https://127.0.0.1:{LocalHubPort}";

        config.Current.ServerAddress = address;
        config.Current.ServerId = Role == PcRole.Client ? SelectedServer!.Info.ServerId : null;
        config.Current.Role = Role.ToString();
        config.Current.Language = LocalizationManager.Instance.Culture.TwoLetterISOLanguageName;

        // Installed copy, server role, server not running yet: set it up now (database, services,
        // firewall). Windows asks once for an administrator. Development copies have no helper.
        if (Role != PcRole.Client && ServerSetupRunner.IsAvailable && !await ServerSetupRunner.IsServerUpAsync().ConfigureAwait(true))
        {
            NextError = null;
            SetupProgress = LocalizationManager.Instance["FirstRun_SettingUpServer"];
            var (ok, message) = await ServerSetupRunner.InstallServerAsync().ConfigureAwait(true);
            SetupProgress = null;
            if (!ok)
            {
                NextError = message;
                return;
            }
        }

        try
        {
            var status = await identity.GetSetupStatusAsync().ConfigureAwait(true);
            config.Save();
            if (status is { IsSetUp: false } && Role != PcRole.Client)
            {
                shell.Navigate<SetupViewModel>();
            }
            else
            {
                shell.Navigate<LoginViewModel>();
            }
        }
        catch (System.Net.Http.HttpRequestException)
        {
            NextError = LocalizationManager.Instance["Server_Unreachable"];
        }
    }
}
