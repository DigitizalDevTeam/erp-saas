using System.Net.Http;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;

namespace ErpPos.Desktop.Login;

/// <summary>
/// Login screen: tap your tile, enter your PIN (LOGIN-POS-SECURITY §3.1). No email, no sign-up.
/// The PIN can be typed on the keyboard or on the on-screen pad (touch).
/// </summary>
public sealed partial class LoginViewModel(IdentityApi api, ShellViewModel shell, DeviceScreenLauncher screens) : ObservableObject, IPageActivated
{
    private const int MaxPinLength = 6;

    public ObservableCollection<LoginTile> Users { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedUser), nameof(CanRecover))]
    public partial LoginTile? SelectedUser { get; set; }

    /// <summary>"Forgot PIN?" is offered on admin tiles only; other users ask an admin.</summary>
    public bool CanRecover => SelectedUser is { RoleCode: "admin" };

    [RelayCommand]
    private void ForgotPin()
    {
        if (SelectedUser is { } user)
        {
            var page = shell.Navigate<RecoverPinViewModel>();
            page.UserId = user.UserId;
            page.DisplayName = user.DisplayName;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinDots))]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    public partial string Pin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Error { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    public bool HasSelectedUser => SelectedUser is not null;

    /// <summary>One dot per digit typed, so the PIN is never shown.</summary>
    public string PinDots => new('●', Pin.Length);

    public void OnActivated() => LoadUsersCommand.Execute(null);

    partial void OnSelectedUserChanged(LoginTile? value)
    {
        Pin = string.Empty;
        Error = value is { IsLocked: true } ? LocalizationManager.Instance["Login_Locked"] : null;
    }

    [RelayCommand]
    private async Task LoadUsersAsync()
    {
        Error = null;
        try
        {
            // The server PC pairs itself; any other unpaired PC must enter a pairing code first.
            if (!await api.EnsurePairedAsync().ConfigureAwait(true))
            {
                shell.Navigate<Pairing.PairingViewModel>();
                return;
            }

            Users.Clear();
            foreach (var tile in await api.GetTilesAsync().ConfigureAwait(true))
            {
                Users.Add(tile);
            }

            SelectedUser = Users.Count == 1 ? Users[0] : null;
        }
        catch (DeviceNotPairedException)
        {
            shell.Navigate<Pairing.PairingViewModel>();
        }
        catch (HttpRequestException)
        {
            Error = LocalizationManager.Instance["Server_Unreachable"];
        }
    }

    [RelayCommand]
    private void Digit(string digit)
    {
        if (Pin.Length < MaxPinLength && digit.Length == 1 && char.IsAsciiDigit(digit[0]))
        {
            Pin += digit;
            Error = null;
        }
    }

    [RelayCommand]
    private void Backspace()
    {
        if (Pin.Length > 0)
        {
            Pin = Pin[..^1];
        }
    }

    private bool CanSubmit() => SelectedUser is not null && Pin.Length >= 4 && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task SubmitAsync()
    {
        if (SelectedUser is null)
        {
            return;
        }

        IsBusy = true;
        var t = LocalizationManager.Instance;
        try
        {
            var result = await api.LoginAsync(SelectedUser.UserId, Pin).ConfigureAwait(true);
            if (result.Success)
            {
                if (result.Language is { } lang)
                {
                    LocalizationManager.Instance.SetLanguage(lang);
                }

                if (result.MustChangePin)
                {
                    shell.Navigate<ChangePinViewModel>();
                }
                else
                {
                    shell.Navigate<Pages.PosHomeViewModel>();
                    screens.OpenForThisPc(); // a till or production screen goes straight into its screen
                }
                return;
            }

            Error = result.ErrorCode switch
            {
                "pin.wrong" => t["Login_WrongPin"],
                "user.locked" => t["Login_Locked"],
                _ => t["Common_Error"],
            };
            Pin = string.Empty;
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

