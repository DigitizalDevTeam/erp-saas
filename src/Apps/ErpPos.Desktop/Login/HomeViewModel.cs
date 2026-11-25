using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Platform.Client;
using ErpPos.Platform.Contracts;

namespace ErpPos.Desktop.Login;

/// <summary>
/// Home placeholder until the app shell with modules exists. Admins see the server connection card
/// (PLAN §2.3 A.6): server name, all LAN addresses, port, and a one-time pairing code for new PCs.
/// </summary>
public sealed partial class HomeViewModel(IdentityApi api, HubApiClient hub, DeviceConfigStore config, ShellViewModel shell)
    : ObservableObject, IPageActivated
{
    public string DisplayName => api.Session?.DisplayName ?? string.Empty;

    public bool IsAdmin => api.IsAdmin;

    [ObservableProperty]
    public partial ServerInfo? Server { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPairingCode))]
    public partial string? PairingCode { get; set; }

    [ObservableProperty]
    public partial DateTimeOffset? PairingExpiresLocal { get; set; }

    public bool HasPairingCode => PairingCode is not null;

    public void OnActivated() => LoadServerCommand.Execute(null);

    [RelayCommand]
    private async Task LoadServerAsync()
    {
        if (IsAdmin && config.Current.ServerUri is { } uri)
        {
            Server = await hub.GetServerInfoAsync(uri).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task CreatePairingCodeAsync()
    {
        try
        {
            var result = await api.CreatePairingCodeAsync().ConfigureAwait(true);
            if (result is not null)
            {
                // Shown as "482 913" so it is easy to read out loud.
                PairingCode = $"{result.Code[..3]} {result.Code[3..]}";
                PairingExpiresLocal = result.ExpiresAtUtc.ToLocalTime();
            }
        }
        catch (HttpRequestException)
        {
            PairingCode = null;
        }
    }

    [RelayCommand]
    private void SwitchUser()
    {
        api.Logout();
        shell.Navigate<LoginViewModel>();
    }
}
