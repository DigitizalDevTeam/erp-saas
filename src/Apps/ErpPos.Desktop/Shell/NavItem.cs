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
/// <param name="Order">Position in the menu.</param>
/// <param name="InFooter">Shown at the bottom of the menu (Settings).</param>
/// <param name="RequiredPermission">Permission needed to see it at any level (null = no check).</param>
public sealed record NavItem(
    string TitleKey,
    SymbolRegular Icon,
    Type PageType,
    string? RequiredRole = null,
    int Order = 100,
    bool InFooter = false,
    string? RequiredPermission = null);
