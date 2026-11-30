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
    bool IsHeader = false)
{
    /// <summary>Text key of the group label shown above the group (null for the top entries).</summary>
    public string? GroupKey => Group is null ? null : "NavGroup_" + Group;

    public bool IsChild => Parent is not null;

    /// <summary>A sub-menu header (no page of its own).</summary>
    public static NavItem Header(string titleKey, SymbolRegular icon, string group, int order) =>
        new(titleKey, icon, typeof(object), Order: order, Group: group, IsHeader: true);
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
        null => 0,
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
