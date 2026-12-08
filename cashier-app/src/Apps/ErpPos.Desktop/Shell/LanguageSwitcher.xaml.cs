using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Desktop.Shell;

/// <summary>
/// Language picker shown in the title bar on every screen. Switches the UI live and remembers the
/// choice for this PC.
/// </summary>
public partial class LanguageSwitcher
{
    public LanguageSwitcher()
    {
        InitializeComponent();
        foreach (var language in LocalizationManager.Supported)
        {
            var item = new MenuItem { Header = language.NativeName, Tag = language.Code, IsCheckable = true };
            item.Click += OnPick;
            Menu.Items.Add(item);
        }

        Refresh();
        LocalizationManager.Instance.PropertyChanged += OnLanguageChanged;
        Unloaded += (_, _) => LocalizationManager.Instance.PropertyChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LocalizationManager.Culture))
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        var current = LocalizationManager.Instance.Culture.TwoLetterISOLanguageName;
        Code.Text = current.ToUpperInvariant();
        foreach (MenuItem item in Menu.Items)
        {
            item.IsChecked = (string)item.Tag == current;
        }
    }

    private void OnClick(object sender, RoutedEventArgs e)
    {
        Menu.PlacementTarget = Toggle;
        Menu.IsOpen = true;
    }

    private void OnPick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string code })
        {
            return;
        }

        LocalizationManager.Instance.SetLanguage(code);

        // Remember for this PC (the login screen and first run use it).
        if (App.Services?.GetService<DeviceConfigStore>() is { } config)
        {
            config.Current.Language = code;
            config.Save();
        }

        // And for the logged-in user, so their next login (on any PC) keeps it.
        if (App.Services?.GetService<IdentityApi>() is { Session: not null } api)
        {
            _ = SaveForUserAsync(api, code);
        }
    }

    private static async Task SaveForUserAsync(IdentityApi api, string code)
    {
        try
        {
            await api.SetOwnLanguageAsync(code).ConfigureAwait(true);
        }
        catch (System.Net.Http.HttpRequestException)
        {
            // offline: the PC setting is already saved; the user's own setting follows next time
        }
    }
}
