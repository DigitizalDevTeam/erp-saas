using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Login;
using ErpPos.Desktop.Services;
using ErpPos.Platform.Contracts;
using System.Net.Http;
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

    private readonly LiveConnection _live;

    public AppShellViewModel(IServiceProvider services, IdentityApi api, ShellViewModel shell, IEnumerable<NavItem> items, LiveConnection live)
    {
        _services = services;
        _api = api;
        _shell = shell;
        _live = live;
        _allItems = items.OrderBy(i => NavGroups.OrderOf(i.Group)).ThenBy(i => i.Order).ToList();
        MenuView = System.Windows.Data.CollectionViewSource.GetDefaultView(MainItems);
        MenuView.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(NavItem.GroupKey)));
    }

    public ObservableCollection<NavItem> MainItems { get; } = [];

    /// <summary>The menu grouped by <see cref="NavItem.GroupKey"/>, groups in erp-saas order (the items are sorted that way).</summary>
    public System.ComponentModel.ICollectionView MenuView { get; }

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
        if (value is null)
        {
            return;
        }

        if (value.IsHeader)
        {
            // A sub-menu header opens / closes its entries; the open page stays selected.
            if (!_expanded.Remove(value.TitleKey))
            {
                _expanded.Add(value.TitleKey);
            }

            RebuildMenu();
            return;
        }

        SelectedFooterItem = null;
        SelectedItem = value;
    }

    /// <summary>Open sub-menus (by header title key).</summary>
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);

    /// <summary>The entries this user may use (headers only when they have an entry).</summary>
    private List<NavItem> _permitted = [];

    /// <summary>Fills the menu: entries of closed sub-menus are hidden; the open page stays selected.</summary>
    private void RebuildMenu()
    {
        var keep = SelectedItem;
        MainItems.Clear();
        foreach (var item in _permitted.Where(i => i.Parent is null || _expanded.Contains(i.Parent)))
        {
            item.IsExpanded = item.IsHeader && _expanded.Contains(item.TitleKey);
            MainItems.Add(item);
        }

        // The open page stays selected; when its sub-menu was just closed, nothing is highlighted.
        SelectedMainItem = keep is not null && MainItems.Contains(keep) ? keep : null;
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
        FooterItems.Clear();
        var allowed = _allItems.Where(i => !i.IsHeader
                && (i.RequiredRole is null || _api.HasRole(i.RequiredRole))
                && (i.RequiredPermission is null || _api.PermissionLevel(i.RequiredPermission) != ErpPos.Identity.Contracts.PermissionMode.None))
            .ToList();
        var parents = allowed.Where(i => i.Parent is not null).Select(i => i.Parent!).ToHashSet(StringComparer.Ordinal);

        // Each header followed by its entries (in their own order); headers without a usable entry are left out.
        _permitted = [];
        foreach (var item in _allItems.Where(i => i.Parent is null && (i.IsHeader ? parents.Contains(i.TitleKey) : allowed.Contains(i))))
        {
            _permitted.Add(item);
            if (item.IsHeader)
            {
                _permitted.AddRange(allowed.Where(c => c.Parent == item.TitleKey).OrderBy(c => c.Order));
            }
        }

        SelectedItem = null;
        RebuildMenu();
        SelectedMainItem = MainItems.FirstOrDefault(i => !i.IsHeader);

        _live.NotificationsChanged -= OnNotificationsChanged;
        _live.NotificationsChanged += OnNotificationsChanged;
        _ = _live.StartAsync();
        _ = RefreshUnreadAsync();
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

        if (value.Tab is { } tab && page is INavTarget target)
        {
            target.Go(tab);
        }
    }

    /// <summary>Switch user, or idle auto-lock: back to the user tiles without closing the app.</summary>
    [RelayCommand]
    public void SwitchUser()
    {
        _live.NotificationsChanged -= OnNotificationsChanged;
        _ = _live.StopAsync();
        _api.Logout();
        _shell.Navigate<LoginViewModel>();
    }

    // ---- notification centre ------------------------------------------------------------------

    public ObservableCollection<NotificationRow> Notifications { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread), nameof(UnreadText))]
    public partial int UnreadCount { get; set; }

    public bool HasUnread => UnreadCount > 0;

    public string UnreadText => UnreadCount > 99 ? "99+" : UnreadCount.ToString(System.Globalization.CultureInfo.CurrentCulture);

    [ObservableProperty]
    public partial bool IsNotificationsOpen { get; set; }

    [ObservableProperty]
    public partial bool HasNoNotifications { get; set; }

    private async void OnNotificationsChanged(object? sender, EventArgs e)
    {
        await RefreshUnreadAsync().ConfigureAwait(true);
        if (IsNotificationsOpen)
        {
            await LoadNotificationsAsync().ConfigureAwait(true);
        }
    }

    private async Task RefreshUnreadAsync()
    {
        try
        {
            UnreadCount = (await _api.GetAsync<UnreadCount>(PlatformApi.NotificationsUnread).ConfigureAwait(true))?.Count ?? 0;
        }
        catch (HttpRequestException)
        {
            // offline: keep the last count
        }
    }

    private async Task LoadNotificationsAsync()
    {
        try
        {
            var list = await _api.GetAsync<List<NotificationDto>>(PlatformApi.Notifications + "?take=50").ConfigureAwait(true) ?? [];
            Notifications.Clear();
            list.ForEach(n => Notifications.Add(new NotificationRow(n)));
            HasNoNotifications = Notifications.Count == 0;
        }
        catch (HttpRequestException)
        {
            HasNoNotifications = Notifications.Count == 0;
        }
    }

    [RelayCommand]
    private async Task ToggleNotificationsAsync()
    {
        IsNotificationsOpen = !IsNotificationsOpen;
        if (IsNotificationsOpen)
        {
            await LoadNotificationsAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task MarkAllReadAsync() => await MarkReadAsync("all").ConfigureAwait(true);

    /// <summary>Clicking a notification marks it read and opens the page it points to.</summary>
    [RelayCommand]
    private async Task OpenNotificationAsync(NotificationRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (!row.IsRead)
        {
            await MarkReadAsync(row.Id.ToString()).ConfigureAwait(true);
        }

        var target = row.Link switch
        {
            "users" => typeof(Pages.UsersViewModel),
            "server" => typeof(Pages.ServerSettingsViewModel),
            "backups" => typeof(Pages.BackupsViewModel),
            "stock" => typeof(Pages.StockViewModel),
            _ => null,
        };
        var item = target is null ? null : FooterItems.Concat(MainItems).FirstOrDefault(i => i.PageType == target);
        if (item is not null)
        {
            IsNotificationsOpen = false;
            SelectedMainItem = item;
        }
    }

    private async Task MarkReadAsync(string id)
    {
        try
        {
            var result = await _api.SendJsonAsync<UnreadCount>(HttpMethod.Post,
                PlatformApi.NotificationRead.Replace("{id}", id, StringComparison.Ordinal), new { }).ConfigureAwait(true);
            UnreadCount = result?.Count ?? UnreadCount;
            await LoadNotificationsAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            // offline: try again later
        }
    }
}

/// <summary>A notification shown in the panel; the text key is translated with its value.</summary>
public sealed class NotificationRow(NotificationDto dto)
{
    public Guid Id { get; } = dto.Id;

    public bool IsRead { get; } = dto.IsRead;

    public string? Link { get; } = dto.Link;

    public string Text
    {
        get
        {
            var t = Localization.LocalizationManager.Instance;
            var template = t[dto.Title];
            return template.StartsWith('[') ? dto.Title + (dto.Body is null ? string.Empty : ": " + dto.Body)
                : string.Format(t.Culture, template, dto.Body);
        }
    }

    public string When => dto.AtUtc.ToLocalTime().ToString("g", Localization.LocalizationManager.Instance.Culture);
}
