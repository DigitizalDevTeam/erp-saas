using System.Windows;
using ErpPos.Desktop.Services;
using Wpf.Ui.Controls;

namespace ErpPos.Desktop.Pages;

/// <summary>The POS in its own window, full screen without the back-office menu.</summary>
public partial class PosWindow : FluentWindow
{
    public PosWindow(PosViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }

    private void OnBackOffice(object sender, RoutedEventArgs e)
    {
        var main = Application.Current.MainWindow;
        if (main is not null)
        {
            if (main.WindowState == WindowState.Minimized)
            {
                main.WindowState = WindowState.Normal;
            }

            main.Activate();
        }
    }

    private void OnExit(object sender, RoutedEventArgs e) => Close();
}

/// <summary>
/// Opens the POS window once per PC and brings it back when asked again. It closes itself when the
/// user logs out or the PC locks, so the next user never finds someone else's session.
/// </summary>
public sealed class PosWindowService
{
    private readonly PosViewModel _vm;
    private PosWindow? _window;

    public PosWindowService(PosViewModel vm, IdentityApi api)
    {
        _vm = vm;
        api.SessionChanged += (_, _) =>
        {
            if (api.Session is null)
            {
                _window?.Close();
            }
        };
    }

    /// <param name="mode">0 retail, 1 restaurant (null = as last used).</param>
    public void Open(int? mode = null)
    {
        if (_window is not null)
        {
            if (mode is { } m)
            {
                _vm.UseMode(m);
            }

            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Maximized;
            }

            _window.Activate();
            return;
        }

        _window = new PosWindow(_vm)
        {
            // Opened from a click in the back office: comes to the front. Opened in the background
            // (e.g. by automation) it doesn't take the focus from what the user is doing.
            ShowActivated = Application.Current.MainWindow?.IsActive ?? true,
        };
        _window.Closed += (_, _) =>
        {
            _window = null;
            _vm.Restaurant.Deactivate();
        };
        _vm.PreferredMode = mode;
        _vm.OnActivated();
        _window.Show();
    }
}
