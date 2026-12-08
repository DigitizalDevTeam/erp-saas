using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Login;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;

namespace ErpPos.Desktop.Pairing;

/// <summary>
/// Pair this PC with the server (PLAN §2.3 B): the admin shows a 6-digit code on the server's
/// connection card; it is entered here once. Afterwards this PC goes straight to the login tiles.
/// </summary>
public sealed partial class PairingViewModel(IdentityApi api, DeviceConfigStore config, ShellViewModel shell) : ObservableObject, Shell.IPageActivated
{
    public string ServerAddress => config.Current.ServerAddress ?? string.Empty;

    /// <summary>Security code of the server this PC reaches; must match the one on the server card.</summary>
    [ObservableProperty]
    public partial string? SecurityCode { get; set; }

    public void OnActivated() => _ = LoadSecurityCodeAsync();

    /// <summary>Called when the screen opens.</summary>
    public async Task LoadSecurityCodeAsync()
    {
        try
        {
            SecurityCode = await api.GetServerSecurityCodeAsync().ConfigureAwait(true);
        }
        catch (System.Net.Http.HttpRequestException)
        {
            SecurityCode = null;
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PairCommand))]
    public partial string Code { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PairCommand))]
    public partial string DeviceName { get; set; } = Environment.MachineName;

    /// <summary>0 back office, 1 POS till, 2 production screen.</summary>
    [ObservableProperty]
    public partial int Kind { get; set; } = 1;

    [ObservableProperty]
    public partial string? Error { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    private bool CanPair() =>
        !IsBusy && Code.Count(char.IsAsciiDigit) == 6 && !string.IsNullOrWhiteSpace(DeviceName);

    [RelayCommand(CanExecute = nameof(CanPair))]
    private async Task PairAsync()
    {
        Error = null;
        IsBusy = true;
        var t = LocalizationManager.Instance;
        try
        {
            var result = await api.PairAsync(Code, DeviceName, Kind).ConfigureAwait(true);
            if (result.Success)
            {
                shell.Navigate<LoginViewModel>();
                return;
            }

            Error = result.ErrorCode switch
            {
                "pair.invalid_code" => t["Pair_InvalidCode"],
                "pair.proof_required" => t["Pair_Err_pair_proof_required"],
                "pair.blocked" => t["Pair_Blocked"],
                _ => t["Common_Error"],
            };
        }
        catch (HttpRequestException)
        {
            Error = t["Server_Unreachable"];
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Wrong server chosen: go back to the first-run choice.</summary>
    [RelayCommand]
    private void ChangeServer()
    {
        config.Current.ServerAddress = null;
        config.Current.ServerId = null;
        config.Current.ServerFingerprint = null;
        config.ClearDevice();
        shell.Navigate<FirstRun.FirstRunViewModel>();
    }
}
