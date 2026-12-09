using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// The first screen after login: two big buttons, Retail POS and Restaurant POS, each opening its
/// full-screen window. Below them: the production screen (users allowed to run it), the admin menu
/// (admins) and switch user. Closing a POS window comes back here.
/// </summary>
public sealed partial class PosHomeViewModel(IdentityApi api, ShellViewModel shell, PosWindowService pos, KitchenWindowService kitchen)
    : ObservableObject, IPageActivated
{
    public string UserName => api.Session?.DisplayName ?? string.Empty;

    public bool CanSell => api.Can(ErpPos.Sales.Contracts.SalesPermissions.Sell);

    public bool CanProduction => api.PermissionLevel(ErpPos.Sales.Contracts.RestaurantPermissions.ProductionScreen) != ErpPos.Identity.Contracts.PermissionMode.None;

    public bool IsAdmin => api.IsAdmin;

    public void OnActivated()
    {
        OnPropertyChanged(nameof(UserName));
        OnPropertyChanged(nameof(CanSell));
        OnPropertyChanged(nameof(CanProduction));
        OnPropertyChanged(nameof(IsAdmin));
    }

    [RelayCommand]
    private void OpenRetail() => pos.Open(0);

    [RelayCommand]
    private void OpenRestaurant() => pos.Open(1);

    [RelayCommand]
    private void OpenProduction() => kitchen.Open();

    [RelayCommand]
    private void OpenMenu() => shell.Navigate<AppShellViewModel>();

    [RelayCommand]
    private void SwitchUser()
    {
        api.Logout();
        shell.Navigate<Login.LoginViewModel>();
    }
}

public partial class PosHomeView
{
    public PosHomeView() => InitializeComponent();
}
