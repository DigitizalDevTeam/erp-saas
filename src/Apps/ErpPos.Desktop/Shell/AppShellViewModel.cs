using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Login;
using ErpPos.Desktop.Services;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Desktop.Shell;

/// <summary>
/// The logged-in app frame: side menu (from module registrations), top bar (user, server status,
/// switch user) and the current page. Collapses the menu to icons on narrow windows (PLAN §2.4).
/// </summary>
public sealed partial class AppShellViewModel : ObservableObject, IPageActivated
{
    private readonly IServiceProvider _services;
    private readonly IdentityApi _api;
    private readonly ShellViewModel _shell;
    private readonly IReadOnlyList<NavItem> _allItems;

    public AppShellViewModel(IServiceProvider services, IdentityApi api, ShellViewModel shell, IEnumerable<NavItem> items)
    {
        _services = services;
        _api = api;
        _shell = shell;
        _allItems = items.OrderBy(i => i.Order).ToList();
    }

    public ObservableCollection<NavItem> MainItems { get; } = [];

    public ObservableCollection<NavItem> FooterItems { get; } = [];

    public string UserName => _api.Session?.DisplayName ?? string.Empty;

    public string UserInitials => string.Concat(UserName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => p[0]));

    /// <summary>The open entry (from either list); drives the page title.</summary>
    [ObservableProperty]
    public partial NavItem? SelectedItem { get; set; }

    /// <summary>Selection of the main list (separate from the footer list, so the two lists don't fight).</summary>
    [ObservableProperty]
    public partial NavItem? SelectedMainItem { get; set; }

    [ObservableProperty]
    public partial NavItem? SelectedFooterItem { get; set; }

    partial void OnSelectedMainItemChanged(NavItem? value)
    {
        if (value is not null)
        {
            SelectedFooterItem = null;
            SelectedItem = value;
        }
    }

    partial void OnSelectedFooterItemChanged(NavItem? value)
    {
        if (value is not null)
        {
            SelectedMainItem = null;
            SelectedItem = value;
        }
    }

    [ObservableProperty]
    public partial object? CurrentPage { get; set; }

    /// <summary>True on narrow windows: menu shows icons only.</summary>
    [ObservableProperty]
    public partial bool IsCompact { get; set; }

    [ObservableProperty]
    public partial bool IsServerOnline { get; set; } = true;

    public void OnActivated()
    {
        MainItems.Clear();
        FooterItems.Clear();
        foreach (var item in _allItems.Where(i => i.RequiredRole is null || _api.HasRole(i.RequiredRole)))
        {
            (item.InFooter ? FooterItems : MainItems).Add(item);
        }

        SelectedMainItem = MainItems.FirstOrDefault();
    }

    partial void OnSelectedItemChanged(NavItem? value)
    {
        if (value is null)
        {
            return;
        }

        var page = _services.GetRequiredService(value.PageType);
        CurrentPage = page;
        if (page is IPageActivated activated)
        {
            activated.OnActivated();
        }
    }

    /// <summary>Switch user, or idle auto-lock: back to the user tiles without closing the app.</summary>
    [RelayCommand]
    public void SwitchUser()
    {
        _api.Logout();
        _shell.Navigate<LoginViewModel>();
    }
}
