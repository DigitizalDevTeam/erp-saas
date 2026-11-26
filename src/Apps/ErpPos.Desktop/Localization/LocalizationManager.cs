using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace ErpPos.Desktop.Localization;

/// <summary>
/// UI text in the user's language (English and Portuguese for now; more languages =
/// one more Strings.xx.resx file, no code change). Bound from XAML with
/// <c>{loc:Loc Key}</c>; switching language updates every open screen at once.
/// </summary>
public sealed class LocalizationManager : INotifyPropertyChanged
{
    private static readonly ResourceManager Resources =
        new("ErpPos.Desktop.Localization.Strings", typeof(LocalizationManager).Assembly);

    private LocalizationManager()
    {
    }

    public static LocalizationManager Instance { get; } = new();

    /// <summary>Languages offered in the app. Code + native name shown in the language picker.</summary>
    public static IReadOnlyList<AppLanguage> Supported { get; } =
    [
        new("en", "English"),
        new("pt", "Português"),
    ];

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>A specific culture (en-GB / pt-PT), so dates read 27/11/2026 and numbers group the local way; texts fall back to the neutral resources.</summary>
    public CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-GB");

    /// <summary>Text for a key; shows [key] when a translation is missing, so gaps are visible in testing.</summary>
    public string this[string key] => Resources.GetString(key, Culture) ?? $"[{key}]";

    public void SetLanguage(string code)
    {
        var culture = CultureInfo.GetCultureInfo(code == "pt" ? "pt-PT" : "en-GB");
        Culture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;

        // "Item[]" tells WPF that every indexer binding must refresh.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Culture)));
    }
}

public sealed record AppLanguage(string Code, string NativeName);
