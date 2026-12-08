using System.Windows.Data;
using System.Windows.Markup;

namespace ErpPos.Desktop.Localization;

/// <summary>XAML: <c>Text="{loc:Loc FirstRun_Title}"</c>. Updates live when the language changes.</summary>
[MarkupExtensionReturnType(typeof(BindingExpression))]
public sealed class LocExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]")
        {
            Source = LocalizationManager.Instance,
            Mode = BindingMode.OneWay,
        };
        return binding.ProvideValue(serviceProvider);
    }
}
