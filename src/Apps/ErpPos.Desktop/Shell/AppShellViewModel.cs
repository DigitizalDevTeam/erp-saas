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
            // Accordion like erp-saas: opening a dropdown closes its siblings (and everything inside them).
            if (!_expanded.Remove(value.TitleKey))
            {
                foreach (var sibling in _headers.Values.Where(h => h.Parent == value.Parent && h.TitleKey != value.TitleKey))
                {
                    Collapse(sibling.TitleKey);
                }

                _expanded.Add(value.TitleKey);
            }

            RebuildMenu();
            return;
        }

        SelectedFooterItem = null;
        SelectedItem = value;
    }

    private void Collapse(string key)
    {
        if (_expanded.Remove(key))
        {
            foreach (var child in _headers.Values.Where(h => h.Parent == key))
            {
                Collapse(child.TitleKey);
            }
        }
    }

    /// <summary>"Dashboard › Accounting › Reports": the dropdowns above the open page (the erp-saas breadcrumb).</summary>
    [ObservableProperty]
    public partial string Breadcrumb { get; set; } = string.Empty;

    /// <summary>Open sub-menus (by header title key).</summary>
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);

    /// <summary>The entries this user may use (headers only when they have an entry).</summary>
    private List<NavItem> _permitted = [];

    /// <summary>Fills the menu: an entry shows only when every dropdown above it is open; the open page stays selected.</summary>
    private void RebuildMenu()
    {
        var keep = SelectedItem;
        MainItems.Clear();
        foreach (var item in _permitted.Where(i => IsVisible(i)))
        {
            item.IsExpanded = item.IsHeader && _expanded.Contains(item.TitleKey);
            MainItems.Add(item);
        }

        // The open page stays selected; when its dropdown was just closed, nothing is highlighted.
        SelectedMainItem = keep is not null && MainItems.Contains(keep) ? keep : null;
    }

    /// <summary>Headers by title key (a dropdown's entries name it as their Parent).</summary>
    private Dictionary<string, NavItem> _headers = new(StringComparer.Ordinal);

    private bool IsVisible(NavItem item)
    {
        for (var parent = item.Parent; parent is not null; parent = _headers.GetValueOrDefault(parent)?.Parent)
        {
            if (!_expanded.Contains(parent))
            {
                return false;
            }
        }

        return true;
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

    private const double SidebarMin = 180;
    private const double SidebarMax = 480;

    private static string SidebarFile =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ErpPos", "sidebar-width.txt");

    /// <summary>Menu width, dragged on its right edge (180–480) and remembered on this PC.</summary>
    [ObservableProperty]
    public partial double SidebarWidth { get; set; } = LoadSidebarWidth();

    partial void OnSidebarWidthChanged(double value)
    {
        var clamped = Math.Clamp(value, SidebarMin, SidebarMax);
        if (clamped != value)
        {
            SidebarWidth = clamped;
        }
    }

    private static double LoadSidebarWidth()
    {
        try
        {
            return System.IO.File.Exists(SidebarFile)
                && double.TryParse(System.IO.File.ReadAllText(SidebarFile), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w)
                ? Math.Clamp(w, SidebarMin, SidebarMax)
                : 240;
        }
        catch (System.IO.IOException)
        {
            return 240;
        }
        catch (UnauthorizedAccessException)
        {
            return 240;
        }
    }

    public void SaveSidebarWidth()
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(SidebarFile)!);
            System.IO.File.WriteAllText(SidebarFile, SidebarWidth.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (System.IO.IOException)
        {
            // not remembered: the default width next time
        }
        catch (UnauthorizedAccessException)
        {
            // not remembered
        }
    }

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
            .ToHashSet();
        _headers = _allItems.Where(i => i.IsHeader).GroupBy(i => i.TitleKey).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var children = _allItems.Where(i => i.Parent is not null).ToLookup(i => i.Parent!);

        // Depth-first: each dropdown followed by its entries (dropdowns inside dropdowns, any depth);
        // a dropdown with nothing usable under it is left out.
        bool HasUsable(NavItem header) => children[header.TitleKey].Any(c => c.IsHeader ? HasUsable(c) : allowed.Contains(c));
        void Add(NavItem item, int depth)
        {
            item.Depth = depth;
            _permitted.Add(item);
            if (item.IsHeader)
            {
                foreach (var c in children[item.TitleKey].OrderBy(c => c.Order).Where(c => c.IsHeader ? HasUsable(c) : allowed.Contains(c)))
                {
                    Add(c, depth + 1);
                }
            }
        }

        _permitted = [];
        foreach (var item in _allItems.Where(i => i.Parent is null && (i.IsHeader ? HasUsable(i) : allowed.Contains(i))))
        {
            Add(item, 0);
        }

        // Start on the first page the user may open (Dashboard ▸ Accounting ▸ Overview), with its dropdowns open.
        SelectedItem = null;
        _expanded.Clear();
        if (_permitted.FirstOrDefault(i => !i.IsHeader) is { } first)
        {
            for (var parent = first.Parent; parent is not null; parent = _headers.GetValueOrDefault(parent)?.Parent)
            {
                _expanded.Add(parent);
            }
        }

        RebuildMenu();
        SelectedMainItem = MainItems.FirstOrDefault(i => !i.IsHeader);

        _live.NotificationsChanged -= OnNotificationsChanged;
        _live.NotificationsChanged += OnNotificationsChanged;
        _ = _live.StartAsync();
        _ = RefreshUnreadAsync();
        _ = CheckCloudAsync();
    }


    /// <summary>Admins see a banner until this Server PC is paired with ERP SaaS (POS-LAN-PLAN §5A step 1).</summary>
    [ObservableProperty]
    public partial bool ShowCloudBanner { get; set; }

    /// <summary>Top bar ERP SaaS icon (admins): not connected / connected / downloading / offline.</summary>
    [ObservableProperty]
    public partial bool HasCloudIcon { get; set; }

    [ObservableProperty]
    public partial Wpf.Ui.Controls.SymbolRegular CloudIconSymbol { get; set; } = Wpf.Ui.Controls.SymbolRegular.Cloud24;

    [ObservableProperty]
    public partial string CloudIconKey { get; set; } = "Cloud_Title";

    private System.Windows.Threading.DispatcherTimer? _cloudTimer;

    private async Task CheckCloudAsync()
    {
        if (_cloudTimer is null)
        {
            _cloudTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _cloudTimer.Tick += async (_, _) => await RefreshCloudIconAsync().ConfigureAwait(true);
            _cloudTimer.Start();
        }

        await RefreshCloudIconAsync().ConfigureAwait(true);
    }

    private async Task RefreshCloudIconAsync()
    {
        try
        {
            var status = _api.Session is not null && _api.Can("settings.manage")
                ? await _api.GetAsync<CloudStatusDto>(CloudRoutes.Status).ConfigureAwait(true)
                : null;
            HasCloudIcon = status is not null;
            ShowCloudBanner = status is { Paired: false } && !_bannerDismissed;
            (CloudIconSymbol, CloudIconKey) = status switch
            {
                null or { Paired: false } => (Wpf.Ui.Controls.SymbolRegular.CloudOff24, "Cloud_NotConnected"),
                { Syncing: true } => (Wpf.Ui.Controls.SymbolRegular.CloudArrowDown24, "Cloud_Syncing"),
                { Online: true, LastError: null } => (Wpf.Ui.Controls.SymbolRegular.CloudCheckmark24, "Cloud_Online"),
                { Online: true } => (Wpf.Ui.Controls.SymbolRegular.CloudDismiss24, "Cloud_SyncError"),
                _ => (Wpf.Ui.Controls.SymbolRegular.CloudOff24, "Cloud_Offline"),
            };
        }
        catch (HttpRequestException)
        {
            HasCloudIcon = false;
        }
    }

    private bool _bannerDismissed;

    [RelayCommand]
    private void OpenCloudSettings()
    {
        _bannerDismissed = true;
        ShowCloudBanner = false;
        OpenPage(typeof(Pages.ServerSettingsViewModel));
    }

    /// <summary>Selects a page's menu entry, opening the dropdowns above it first. False when the user may not open it.</summary>
    private bool OpenPage(Type pageType)
    {
        var item = _permitted.FirstOrDefault(i => !i.IsHeader && i.PageType == pageType);
        if (item is null)
        {
            return false;
        }

        for (var parent = item.Parent; parent is not null; parent = _headers.GetValueOrDefault(parent)?.Parent)
        {
            _expanded.Add(parent);
        }

        RebuildMenu();
        SelectedMainItem = item;
        return true;
    }

    partial void OnSelectedItemChanged(NavItem? value)
    {
        if (value is null)
        {
            return;
        }

        // Highlight the dropdowns above the page and show them as the breadcrumb.
        var chain = new List<string>();
        for (var parent = value.Parent; parent is not null; parent = _headers.GetValueOrDefault(parent)?.Parent)
        {
            chain.Insert(0, parent);
        }

        foreach (var header in _headers.Values)
        {
            header.IsActiveBranch = chain.Contains(header.TitleKey);
        }

        var t = Localization.LocalizationManager.Instance;
        Breadcrumb = string.Join("  ›  ", chain.Select(k => t[k]));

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
            _ => null,
        };
        var item = target is null ? null : _permitted.FirstOrDefault(i => !i.IsHeader && i.PageType == target);
        if (item is not null)
        {
            IsNotificationsOpen = false;
            // The entry may sit in a closed dropdown: open the dropdowns above it first.
            for (var parent = item.Parent; parent is not null; parent = _headers.GetValueOrDefault(parent)?.Parent)
            {
                _expanded.Add(parent);
            }

            RebuildMenu();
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
