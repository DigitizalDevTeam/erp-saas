using System.ComponentModel;
using System.Windows.Markup;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Shell;
using Wpf.Ui.Controls;

namespace ErpPos.Desktop;

public partial class MainWindow : FluentWindow
{
    public MainWindow(ShellViewModel shell)
    {
        DataContext = shell;
        InitializeComponent();

        // WPF formats dates and numbers in bindings with the window's Language (en-US by default).
        // Follow the app language so dates show as 25/11/2026 in Portuguese.
        ApplyLanguage();
        LocalizationManager.Instance.PropertyChanged += OnLocalizationChanged;
        Closed += (_, _) => LocalizationManager.Instance.PropertyChanged -= OnLocalizationChanged;
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LocalizationManager.Culture))
        {
            ApplyLanguage();
        }
    }

    private void ApplyLanguage()
    {
        var culture = LocalizationManager.Instance.Culture;
        var tag = culture.TwoLetterISOLanguageName == "pt" ? "pt-PT" : "en-GB";
        Language = XmlLanguage.GetLanguage(tag);
    }
}
