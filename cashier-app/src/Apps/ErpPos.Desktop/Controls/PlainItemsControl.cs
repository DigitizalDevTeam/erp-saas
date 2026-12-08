using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace ErpPos.Desktop.Controls;

/// <summary>
/// An ItemsControl whose items' contents (buttons, text) are visible to UI Automation and screen
/// readers. The standard ItemsControl exposes each item as an opaque "data item" without children,
/// so buttons inside templates can't be reached.
/// </summary>
public sealed class PlainItemsControl : ItemsControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}
