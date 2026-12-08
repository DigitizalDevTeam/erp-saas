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

            await RefreshCloudAsync().ConfigureAwait(true);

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


    // ---- ERP SaaS link (POS-LAN-PLAN §5A step 1) ----

    /// <summary>Null when this user may not manage the link (card hidden) or the server is offline.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCloud), nameof(CloudPaired), nameof(CloudNotPaired), nameof(CloudBranches), nameof(CloudErrors), nameof(CloudStateKey), nameof(CloudLastSync), nameof(CloudOutboxText), nameof(HasCloudQuarantine), nameof(CloudProblems))]
    public partial CloudStatusDto? Cloud { get; set; }

    public bool HasCloud => Cloud is not null;

    /// <summary>"Sales waiting to send: 3 · Refused: 1" (P4).</summary>
    public string CloudOutboxText => Cloud is null ? string.Empty
        : string.Format(Localization.LocalizationManager.Instance.Culture, Localization.LocalizationManager.Instance["Cloud_Outbox"], Cloud.Waiting, Cloud.Quarantined);

    public bool HasCloudQuarantine => Cloud is { Quarantined: > 0 };

    /// <summary>Why sales are waiting or were refused (newest first).</summary>
    public IReadOnlyList<string> CloudProblems => Cloud?.Problems is { } list
        ? [.. list.Select(p => $"{DateTime.SpecifyKind(p.CreatedAtUtc, DateTimeKind.Utc).ToLocalTime():g} · {(p.Quarantined ? Localization.LocalizationManager.Instance["Cloud_Refused"] : Localization.LocalizationManager.Instance["Cloud_Waiting"])}: {p.Error}")]
        : [];

    [RelayCommand]
    private async Task CloudRetryAsync()
    {
        await api.SendJsonAsync<CloudResult>(HttpMethod.Post, CloudRoutes.RetryQuarantined, new { }).ConfigureAwait(true);
        await FollowSyncAsync().ConfigureAwait(true);
    }

    public string CloudLastSync => Cloud?.LastPullAtUtc is { } t
        ? DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime().ToString("g", Localization.LocalizationManager.Instance.Culture)
        : "—";

    public bool CloudPaired => Cloud?.Paired == true;

    public bool CloudNotPaired => Cloud is { Paired: false };

    public string CloudBranches => Cloud is null ? string.Empty : string.Join(", ", Cloud.Branches.Select(b => b.Name));

    /// <summary>Entities whose last pull failed, one per line.</summary>
    public string CloudErrors => Cloud is null ? string.Empty
        : string.Join(Environment.NewLine, Cloud.Entities.Where(e => e.LastError is not null).Select(e => $"{e.Entity}: {e.LastError}"));

    public string CloudStateKey => Cloud switch
    {
        { Syncing: true } => "Cloud_Syncing",
        { Online: true } => "Cloud_Online",
        _ => "Cloud_Offline",
    };

    [ObservableProperty]
    public partial string CloudUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CloudCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? CloudMessage { get; set; }

    [ObservableProperty]
    public partial bool CloudBusy { get; set; }

    private async Task RefreshCloudAsync()
    {
        Cloud = await api.GetAsync<CloudStatusDto>(CloudRoutes.Status).ConfigureAwait(true);
        if (Cloud?.BaseUrl is { } url)
        {
            CloudUrl = url;
        }
    }

    [RelayCommand]
    private async Task CloudPairAsync()
    {
        CloudBusy = true;
        CloudMessage = null;
        try
        {
            var result = await api.SendJsonLongAsync<CloudResult>(HttpMethod.Post, CloudRoutes.Pair, new CloudPairRequest(CloudUrl.Trim(), CloudCode.Trim()))
                .ConfigureAwait(true);
            if (result is { Success: true })
            {
                CloudCode = string.Empty;
                CloudMessage = Localization.LocalizationManager.Instance["Cloud_Paired"];
                _ = FollowSyncAsync();
            }
            else
            {
                CloudMessage = result?.ErrorMessage ?? Localization.LocalizationManager.Instance["Cloud_PairFailed"];
            }

            await RefreshCloudAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            CloudMessage = Localization.LocalizationManager.Instance["Cloud_PairFailed"];
        }
        finally
        {
            CloudBusy = false;
        }
    }

    [RelayCommand]
    private async Task CloudSyncNowAsync()
    {
        await api.SendJsonAsync<CloudResult>(HttpMethod.Post, CloudRoutes.SyncNow, new { }).ConfigureAwait(true);
        CloudMessage = Localization.LocalizationManager.Instance["Cloud_SyncStarted"];
        await FollowSyncAsync().ConfigureAwait(true);
    }

    /// <summary>Pull catalog: download all products, users, tables, customers, stock… again into this server.</summary>
    [RelayCommand]
    private async Task CloudPullCatalogAsync()
    {
        var result = await api.SendJsonAsync<CloudResult>(HttpMethod.Post, CloudRoutes.PullCatalog, new { }).ConfigureAwait(true);
        CloudMessage = result is { Success: true } ? Localization.LocalizationManager.Instance["Cloud_PullStarted"] : result?.ErrorMessage;
        await FollowSyncAsync().ConfigureAwait(true);
    }

    /// <summary>Refreshes the card every 2 s while the server downloads (up to 10 minutes).</summary>
    private async Task FollowSyncAsync()
    {
        await Task.Delay(1500).ConfigureAwait(true);
        await RefreshCloudAsync().ConfigureAwait(true);
        for (var i = 0; i < 300 && Cloud is { Syncing: true }; i++)
        {
            await Task.Delay(2000).ConfigureAwait(true);
            await RefreshCloudAsync().ConfigureAwait(true);
        }

        if (Cloud is { Syncing: false, LastError: null } && CloudMessage is not null)
        {
            CloudMessage = Localization.LocalizationManager.Instance["Cloud_PullDone"];
        }
    }

    [RelayCommand]
    private async Task CloudUnpairAsync()
    {
        if (System.Windows.MessageBox.Show(Localization.LocalizationManager.Instance["Cloud_UnpairConfirm"], Localization.LocalizationManager.Instance["Cloud_Title"],
                System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.Yes)
        {
            return;
        }

        await api.SendJsonAsync<CloudResult>(HttpMethod.Post, CloudRoutes.Unpair, new { }).ConfigureAwait(true);
        CloudMessage = null;
        await RefreshCloudAsync().ConfigureAwait(true);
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
