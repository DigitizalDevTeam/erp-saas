using System.Globalization;
using System.Windows.Data;
using ErpPos.Desktop.Localization;

namespace ErpPos.Desktop.Shell;

/// <summary>
/// [role code, role name] → label. Seeded system roles (admin, cashier…) are shown in the UI language
/// ("Role_cashier" → "Caixa"); roles an admin created keep the name they were given.
/// </summary>
public sealed class RoleNameConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var code = values.Length > 0 ? values[0] as string : null;
        var name = values.Length > 1 ? values[1] as string : null;
        if (!string.IsNullOrEmpty(code))
        {
            var key = "Role_" + code;
            var translated = LocalizationManager.Instance[key];
            if (translated != $"[{key}]")
            {
                return translated;
            }
        }

        return name ?? code ?? string.Empty;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
