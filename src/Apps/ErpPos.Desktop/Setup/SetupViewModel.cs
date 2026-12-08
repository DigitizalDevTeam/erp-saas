using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Login;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Platform.Contracts;

namespace ErpPos.Desktop.Setup;

/// <summary>
/// Server setup (server PC only, first run): ERP SaaS is required. The owner's (or a POS manager's) ERP SaaS
/// address, e-mail and password connect this server; the company, branches, users and all POS data come from it.
/// </summary>
public sealed partial class SetupViewModel(IdentityApi api, ShellViewModel shell) : ObservableObject
{
    [ObservableProperty]
    public partial string CloudUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Email { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Error { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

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
        Error = null;
        try
        {
            var result = await api.RunCloudSetupAsync(new CloudSetupRequest(CloudUrl.Trim(), Email.Trim(), Password)).ConfigureAwait(true);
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
