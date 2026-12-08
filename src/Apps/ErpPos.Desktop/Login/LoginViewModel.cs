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
    [NotifyPropertyChangedFor(nameof(HasSelectedUser), nameof(CanRecover), nameof(ShowPinPad))]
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
        if (value is not null)
        {
            ShowPasswordLogin = false;
        }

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
                Opened(result, result.MustChangePin);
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

    // ---- E-mail and password (ERP SaaS users without a PIN; checked on the Server PC, works offline) ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPinPad))]
    public partial bool ShowPasswordLogin { get; set; }

    public bool ShowPinPad => HasSelectedUser && !ShowPasswordLogin;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PasswordSubmitCommand))]
    public partial string Email { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PasswordSubmitCommand))]
    public partial string Password { get; set; } = string.Empty;

    [RelayCommand]
    private void UsePassword()
    {
        SelectedUser = null;
        Error = null;
        ShowPasswordLogin = true;
    }

    private bool CanPasswordSubmit() => Email.Contains('@', StringComparison.Ordinal) && Password.Length > 0 && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanPasswordSubmit))]
    private async Task PasswordSubmitAsync()
    {
        IsBusy = true;
        var t = LocalizationManager.Instance;
        try
        {
            var result = await api.PasswordLoginAsync(Email.Trim(), Password).ConfigureAwait(true);
            Password = string.Empty;
            if (result.Success)
            {
                Opened(result, mustChangePin: false); // a PIN can be set later from the user menu
                return;
            }

            Error = result.ErrorCode switch
            {
                "password.wrong" => t["Login_WrongPassword"],
                "password.not_synced" => t["Login_PasswordNotSynced"],
                "user.locked" => t["Login_Locked"],
                "user.inactive" => t["Login_WrongPassword"],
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

    private void Opened(LoginResult result, bool mustChangePin)
    {
        if (result.Language is { } lang)
        {
            LocalizationManager.Instance.SetLanguage(lang);
        }

        if (mustChangePin)
        {
            shell.Navigate<ChangePinViewModel>();
        }
        else
        {
            shell.Navigate<Pages.PosHomeViewModel>();
            screens.OpenForThisPc(); // a till or production screen goes straight into its screen
        }
    }
}

