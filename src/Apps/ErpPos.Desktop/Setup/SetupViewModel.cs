using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Login;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;

namespace ErpPos.Desktop.Setup;

/// <summary>Server setup: company, first branch and the first admin (name + PIN). Only on the server PC.</summary>
public sealed partial class SetupViewModel(IdentityApi api, ShellViewModel shell) : ObservableObject
{
    [ObservableProperty]
    public partial string CompanyName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TaxNumber { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Currency { get; set; } = "MZN";

    [ObservableProperty]
    public partial string BranchName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AdminName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Pin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PinRepeat { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Error { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    // ---- From ERP SaaS (recommended): company, branch, users and all POS data come from the cloud ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseManual))]
    public partial bool UseCloud { get; set; } = true;

    public bool UseManual => !UseCloud;

    [ObservableProperty]
    public partial string CloudUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Email { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [RelayCommand]
    private void ToggleMode()
    {
        UseCloud = !UseCloud;
        Error = null;
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        var t = LocalizationManager.Instance;
        if (string.IsNullOrWhiteSpace(CloudUrl) || !Email.Contains('@', StringComparison.Ordinal) || Password.Length == 0)
        {
            Error = t["Setup_CloudRequired"];
            return;
        }

        IsBusy = true;
        Error = t["Login_Connecting"];
        try
        {
            var result = await api.RunCloudSetupAsync(new Platform.Contracts.CloudSetupRequest(CloudUrl.Trim(), Email.Trim(), Password)).ConfigureAwait(true);
            if (!result.Success)
            {
                Error = result.ErrorCode switch
                {
                    "password.wrong" => t["Login_WrongPassword"],
                    "cloud.forbidden" => t["Login_CloudForbidden"],
                    "cloud.certificate" => t["Cloud_Certificate"],
                    "cloud.connect" => t["Cloud_PairFailed"],
                    "setup.done" => t["Setup_AlreadyDone"],
                    _ => result.ErrorMessage ?? t["Common_Error"],
                };
                return;
            }

            Password = string.Empty;
            Error = null;
            shell.Navigate<LoginViewModel>(); // every ERP SaaS user can sign in now (e-mail + password, or PIN)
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

    [RelayCommand]
    private async Task CreateAsync()
    {
        Error = null;
        var t = LocalizationManager.Instance;
        if (string.IsNullOrWhiteSpace(CompanyName) || string.IsNullOrWhiteSpace(BranchName) || string.IsNullOrWhiteSpace(AdminName))
        {
            Error = t["Setup_Required"];
            return;
        }

        if (Pin != PinRepeat)
        {
            Error = t["Setup_PinMismatch"];
            return;
        }

        IsBusy = true;
        try
        {
            var result = await api.RunSetupAsync(new SetupRequest(
                CompanyName, TaxNumber, Currency, LocalizationManager.Instance.Culture.TwoLetterISOLanguageName,
                BranchName, AdminName, Pin)).ConfigureAwait(true);

            if (!result.Success)
            {
                Error = result.ErrorCode switch
                {
                    "pin.format" => t["Pin_Format"],
                    "pin.trivial" => t["Pin_Trivial"],
                    "setup.done" => t["Setup_AlreadyDone"],
                    _ => result.ErrorMessage ?? t["Common_Error"],
                };
                return;
            }

            shell.Navigate<RecoveryKeyViewModel>().RecoveryKey = result.RecoveryKey ?? string.Empty;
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
}

/// <summary>Shows the admin recovery key once (LOGIN-POS-SECURITY §3.3).</summary>
public sealed partial class RecoveryKeyViewModel(ShellViewModel shell) : ObservableObject
{
    [ObservableProperty]
    public partial string RecoveryKey { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    public partial bool SavedConfirmed { get; set; }

    [RelayCommand]
    private void Copy() => System.Windows.Clipboard.SetText(RecoveryKey);

    private bool CanContinue() => SavedConfirmed;

    [RelayCommand(CanExecute = nameof(CanContinue))]
    private void Continue() => shell.Navigate<LoginViewModel>();
}
