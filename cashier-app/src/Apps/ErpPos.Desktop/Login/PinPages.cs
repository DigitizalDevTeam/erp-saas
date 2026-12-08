using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;

namespace ErpPos.Desktop.Login;

/// <summary>After logging in with a temporary PIN the user must choose their own PIN (LOGIN-POS-SECURITY §3.3).</summary>
public sealed partial class ChangePinViewModel(IdentityApi api, ShellViewModel shell) : ObservableObject
{
    public string DisplayName => api.Session?.DisplayName ?? string.Empty;

    [ObservableProperty]
    public partial string NewPin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewPinRepeat { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Error { get; set; }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var t = LocalizationManager.Instance;
        if (NewPin != NewPinRepeat)
        {
            Error = t["Setup_PinMismatch"];
            return;
        }

        try
        {
            var result = await api.ChangeOwnPinAsync(NewPin).ConfigureAwait(true);
            if (result.Success)
            {
                shell.Navigate<Pages.PosHomeViewModel>();
                return;
            }

            Error = PinErrors.Translate(result.ErrorCode);
        }
        catch (HttpRequestException)
        {
            Error = t["Server_Unreachable"];
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        api.Logout();
        shell.Navigate<LoginViewModel>();
    }
}

/// <summary>"Forgot PIN?" on an admin tile: recovery key + new PIN; a new recovery key is shown once.</summary>
public sealed partial class RecoverPinViewModel(IdentityApi api, ShellViewModel shell) : ObservableObject
{
    public Guid UserId { get; set; }

    [ObservableProperty]
    public partial string DisplayName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string RecoveryKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewPin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewPinRepeat { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Error { get; set; }

    [RelayCommand]
    private async Task RecoverAsync()
    {
        var t = LocalizationManager.Instance;
        if (NewPin != NewPinRepeat)
        {
            Error = t["Setup_PinMismatch"];
            return;
        }

        try
        {
            var result = await api.RecoverAdminAsync(UserId, RecoveryKey, NewPin).ConfigureAwait(true);
            if (result.Success)
            {
                // Same page as at setup: the new key must be saved before continuing.
                shell.Navigate<Setup.RecoveryKeyViewModel>().RecoveryKey = result.NewRecoveryKey ?? string.Empty;
                return;
            }

            Error = result.ErrorCode switch
            {
                "recover.wrong_key" => t["Recover_WrongKey"],
                "user.locked" => t["Login_Locked"],
                _ => PinErrors.Translate(result.ErrorCode),
            };
        }
        catch (HttpRequestException)
        {
            Error = t["Server_Unreachable"];
        }
    }

    [RelayCommand]
    private void Cancel() => shell.Navigate<LoginViewModel>();
}

internal static class PinErrors
{
    public static string Translate(string? code)
    {
        var t = LocalizationManager.Instance;
        return code switch
        {
            "pin.format" => t["Pin_Format"],
            "pin.trivial" => t["Pin_Trivial"],
            _ => t["Common_Error"],
        };
    }
}

public partial class ChangePinView
{
    public ChangePinView() => InitializeComponent();
}

public partial class RecoverPinView
{
    public RecoverPinView() => InitializeComponent();
}
