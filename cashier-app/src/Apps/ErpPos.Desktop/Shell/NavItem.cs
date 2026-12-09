using Wpf.Ui.Controls;

namespace ErpPos.Desktop.Shell;

/// <summary>
/// A menu entry. Each module registers its own entries (PLAN §2.2: no central hard-coded sidebar);
/// entries the user's role can't use are hidden.
/// </summary>
/// <param name="TitleKey">Localization key of the label.</param>
/// <param name="Icon">Fluent icon.</param>
/// <param name="PageType">The page view model opened by the entry.</param>
/// <param name="RequiredRole">Role code needed to see it (null = everyone). Replaced by permissions later.</param>
/// <param name="Order">Position inside its group.</param>
/// <param name="InFooter">Unused: kept so older registrations compile; every entry is in its group now.</param>
/// <param name="RequiredPermission">Permission needed to see it at any level (null = no check).</param>
/// <param name="Group">Menu group (<see cref="NavGroups"/>); null = top, without a label (Home).</param>
/// <param name="Parent">Title key of the sub-menu header this entry sits under (erp-saas style ▸ menus); null = directly in the group.</param>
/// <param name="Tab">What to open on the page (a tab index or a filter), passed through <see cref="INavTarget"/>.</param>
/// <param name="IsHeader">A sub-menu header: a click opens / closes its entries instead of a page.</param>
public sealed record NavItem(
    string TitleKey,
    SymbolRegular Icon,
    Type PageType,
    string? RequiredRole = null,
    int Order = 100,
    bool InFooter = false,
    string? RequiredPermission = null,
    string? Group = null,
    string? Parent = null,
    int? Tab = null,
    bool IsHeader = false) : System.ComponentModel.INotifyPropertyChanged
{
    /// <summary>Text key of the system the entry belongs to (its top-level dropdown).</summary>
    public string? GroupKey => Group is null ? null : "NavGroup_" + Group;

    public bool IsChild => Parent is not null;

    /// <summary>A system dropdown at the top of the menu (erp-saas Dashboard, HRM System, …): icon, text and chevron.</summary>
    public bool IsRoot => Parent is null;

    /// <summary>A page entry inside a dropdown: a small dot instead of an icon, like the erp-saas sub-menus.</summary>
    public bool IsDotted => IsChild && !IsHeader;

    private bool _isActiveBranch;

    /// <summary>The open page sits under this dropdown (the erp-saas active menu is highlighted). Set by the shell.</summary>
    public bool IsActiveBranch
    {
        get => _isActiveBranch;
        set
        {
            if (_isActiveBranch != value)
            {
                _isActiveBranch = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsActiveBranch)));
            }
        }
    }

    private bool _isExpanded;

    /// <summary>A header's sub-menu is open (› closed, ⌄ open). Set by the shell; not part of the entry's identity.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded != value)
            {
                _isExpanded = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsExpanded)));
            }
        }
    }

    private int _depth;

    /// <summary>Nesting level: 0 directly under the group label, 1 inside a dropdown, 2 inside a dropdown in a dropdown… Set by the shell.</summary>
    public int Depth
    {
        get => _depth;
        set
        {
            if (_depth != value)
            {
                _depth = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Depth)));
            }
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    // Identity = the registration; the open / closed state and the event don't count (the menu list compares entries).
    public bool Equals(NavItem? other) =>
        other is not null && TitleKey == other.TitleKey && PageType == other.PageType && Tab == other.Tab && Group == other.Group && Parent == other.Parent;

    public override int GetHashCode() => HashCode.Combine(TitleKey, PageType, Tab, Group, Parent);

    /// <summary>A sub-menu header (no page of its own).</summary>
    public static NavItem Header(string titleKey, SymbolRegular icon, string group, int order, string? parent = null) =>
        new(titleKey, icon, typeof(object), Order: order, Group: group, Parent: parent, IsHeader: true);
}

/// <summary>A page a menu entry can open on a given tab or filter (<see cref="NavItem.Tab"/>).</summary>
public interface INavTarget
{
    void Go(int tab);
}

/// <summary>
/// Menu groups, in the order of the erp-saas sidebar (Dashboard, HRM, Accounting, CRM, Projects,
/// User management, Products, POS, Expenses, Support, Settings). Groups without entries are not shown.
/// </summary>
public static class NavGroups
{
    public const string Dashboard = "dashboard";
    public const string Hrm = "hrm";
    public const string Accounting = "accounting";
    public const string Crm = "crm";
    public const string Projects = "projects";
    public const string Users = "users";
    public const string Products = "products";
    public const string Pos = "pos";
    public const string Expenses = "expenses";
    public const string Support = "support";
    public const string Settings = "settings";

    public static int OrderOf(string? group) => group switch
    {
        null => -1,
        Dashboard => 0,
        Hrm => 1,
        Accounting => 2,
        Crm => 3,
        Projects => 4,
        Users => 5,
        Products => 6,
        Pos => 7,
        Expenses => 8,
        Support => 9,
        Settings => 10,
        _ => 99,
    };
}
