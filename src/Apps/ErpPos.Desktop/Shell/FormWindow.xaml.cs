using System.Windows;

namespace ErpPos.Desktop.Shell;

/// <summary>The modal window a <see cref="FormHost"/> shows its form in (erp-saas create / edit modal).</summary>
public partial class FormWindow
{
    private readonly FormHost _host;
    private bool _busy;

    public FormWindow(FormHost host, UIElement form, bool editing)
    {
        InitializeComponent();
        _host = host;
        Title = host.Title;
        Bar.Title = host.Title;
        Width = host.FormWidth;
        Body.Content = form;
        if (!string.IsNullOrEmpty(host.SaveText))
        {
            SaveButton.Content = host.SaveText;
        }

        SaveButton.Visibility = host.SaveCommand is null ? Visibility.Collapsed : Visibility.Visible;
        if (host.AltCommand is not null)
        {
            AltButton.Content = host.AltText;
            AltButton.Visibility = Visibility.Visible;
        }

        DeleteButton.Visibility = editing && host.DeleteCommand is not null ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => (form as FrameworkElement)?.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
    }

    /// <summary>Gives the form back to its host (it is shown again next time).</summary>
    internal void Detach() => Body.Content = null;

    private async void OnSave(object sender, RoutedEventArgs e) => await RunAsync(_host.SaveAsync).ConfigureAwait(true);

    private async void OnAlt(object sender, RoutedEventArgs e) => await RunAsync(_host.AltAsync).ConfigureAwait(true);

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        var t = Localization.LocalizationManager.Instance;
        if (MessageBox.Show(this, t["Form_DeleteConfirm"], Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
        {
            await RunAsync(_host.DeleteAsync).ConfigureAwait(true);
        }
    }

    private async Task RunAsync(Func<Task<bool>> action)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        SaveButton.IsEnabled = false;
        try
        {
            if (await action().ConfigureAwait(true))
            {
                DialogResult = true;
                return;
            }

            // Failed: the page's message explains why; keep the window open to fix it.
            Error.Text = _host.Message;
            Error.Visibility = string.IsNullOrWhiteSpace(_host.Message) ? Visibility.Collapsed : Visibility.Visible;
        }
        finally
        {
            _busy = false;
            SaveButton.IsEnabled = true;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
