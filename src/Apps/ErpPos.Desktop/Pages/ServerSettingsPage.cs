using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;
using ErpPos.Platform.Client;
using ErpPos.Platform.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Settings → Server & devices (admin): the server connection card (PLAN §2.3 A.6) and the list of
/// paired PCs with revoke, plus which screen this PC opens after login.
/// </summary>
public sealed partial class ServerSettingsViewModel(IdentityApi api, HubApiClient hub, DeviceConfigStore config, DeviceScreenLauncher screens)
    : ObservableObject, IPageActivated
{
    /// <summary>"This PC opens": the admin menu, Retail POS, Restaurant POS or the production screen.</summary>
    public IReadOnlyList<OptionItem> ScreenOptions { get; } =
        [.. DeviceScreens.All.Select((s, i) => new OptionItem(null, "DeviceScreen_" + s, i))];

    [ObservableProperty]
    public partial OptionItem? SelectedScreen { get; set; }

    [ObservableProperty]
    public partial bool ScreenSaved { get; set; }

    partial void OnSelectedScreenChanged(OptionItem? value) => ScreenSaved = false;

    [RelayCommand]
    private void SaveScreen()
    {
        if (SelectedScreen is { } s)
        {
            screens.Save(DeviceScreens.All[s.Value]);
            ScreenSaved = true;
        }
    }

    public ObservableCollection<DeviceRow> Devices { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SecurityCode))]
    public partial ServerInfo? Server { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPairingCode))]
    public partial string? PairingCode { get; set; }

    [ObservableProperty]
    public partial DateTimeOffset? PairingExpiresLocal { get; set; }

    /// <summary>Short code of the HTTPS certificate; PCs being paired show the same code.</summary>
    public string? SecurityCode => Server?.CertificateFingerprint is { Length: > 0 } fp ? Platform.Contracts.ServerTrust.ShortCode(fp) : null;

    public bool HasPairingCode => PairingCode is not null;

    public void OnActivated()
    {
        SelectedScreen = ScreenOptions[DeviceScreens.All.ToList().IndexOf(screens.Screen)];
        ScreenSaved = false;
        RefreshCommand.Execute(null);
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        try
        {
            if (config.Current.ServerUri is { } uri)
            {
                Server = await hub.GetServerInfoAsync(uri).ConfigureAwait(true);
            }

            Devices.Clear();
            foreach (var d in await api.ListDevicesAsync().ConfigureAwait(true))
            {
                Devices.Add(new DeviceRow(d, d.Id == config.Current.DeviceId));
            }
        }
        catch (HttpRequestException)
        {
            // Status bar shows the server as offline; the page keeps what it had.
        }
    }

    [RelayCommand]
    private async Task CreatePairingCodeAsync()
    {
        var result = await api.CreatePairingCodeAsync().ConfigureAwait(true);
        if (result is not null)
        {
            // Shown as "482 913" so it is easy to read out loud.
            PairingCode = $"{result.Code[..3]} {result.Code[3..]}";
            PairingExpiresLocal = result.ExpiresAtUtc.ToLocalTime();
        }
    }

    [RelayCommand]
    private async Task RevokeAsync(DeviceRow? row)
    {
        if (row is null || row.IsThisPc || row.Device.IsRevoked)
        {
            return;
        }

        if (await api.RevokeDeviceAsync(row.Device.Id).ConfigureAwait(true))
        {
            await RefreshAsync().ConfigureAwait(true);
        }
    }
}

/// <summary>A paired PC in the list.</summary>
public sealed record DeviceRow(DeviceSummary Device, bool IsThisPc)
{
    public string KindKey => Device.Kind switch
    {
        1 => "Pair_Kind_Pos",
        2 => "Pair_Kind_Production",
        _ => "Pair_Kind_BackOffice",
    };

    public bool CanRevoke => !IsThisPc && !Device.IsRevoked;
}

public partial class ServerSettingsView
{
    public ServerSettingsView() => InitializeComponent();
}
