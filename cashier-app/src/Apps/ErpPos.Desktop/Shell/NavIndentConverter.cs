using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ErpPos.Desktop.Shell;

/// <summary>
/// Left indent of a menu entry from its nesting depth (erp-saas dropdowns inside dropdowns).
/// Values: [0] depth (int), [1] the menu is narrow (bool) — narrow menus show icons only, without indent.
/// </summary>
public sealed class NavIndentConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var depth = values.Length > 0 && values[0] is int d ? d : 0;
        var compact = values.Length > 1 && values[1] is true;
        // Depth 0 = the system dropdowns (icon column); level 1 lines up under their text, each deeper level steps in.
        return compact || depth == 0 ? new Thickness(0) : new Thickness(20 + (depth * 12), 0, 0, 0);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
