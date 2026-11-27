using System.Globalization;
using System.Windows.Data;

namespace ErpPos.Desktop.Localization;

/// <summary>
/// Shows a code as its translated text in tables: value 1 with parameter "TransferStatus_" →
/// the text of "TransferStatus_1". Used for kinds and statuses in table columns.
/// </summary>
public sealed class LocPrefixConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        LocalizationManager.Instance[$"{parameter}{System.Convert.ToString(value, CultureInfo.InvariantCulture)}"];

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
