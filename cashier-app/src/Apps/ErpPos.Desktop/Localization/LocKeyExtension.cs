using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;

namespace ErpPos.Desktop.Localization;

/// <summary>
/// XAML: <c>Text="{loc:LocKey TitleKey}"</c> — translates a key that comes from data (menu entries,
/// permission names…). Unlike a plain converter it also listens to the language, so the text
/// changes immediately when the user switches language.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class LocKeyExtension(string path) : MarkupExtension
{
    public string Path { get; set; } = path;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new MultiBinding { Converter = LocKeyMultiConverter.Instance, Mode = BindingMode.OneWay };
        binding.Bindings.Add(new Binding(Path));
        binding.Bindings.Add(new Binding(nameof(LocalizationManager.Culture)) { Source = LocalizationManager.Instance });
        return binding.ProvideValue(serviceProvider);
    }
}

/// <summary>[key, culture] → text. The culture value is only there to re-run the conversion on language change.</summary>
public sealed class LocKeyMultiConverter : IMultiValueConverter
{
    public static LocKeyMultiConverter Instance { get; } = new();

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length > 0 && values[0] is string key ? LocalizationManager.Instance[key] : string.Empty;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
