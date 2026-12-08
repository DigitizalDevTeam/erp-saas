using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using ErpPos.Desktop.Localization;

namespace ErpPos.Desktop.Shell;

/// <summary>
/// Shell view: switches the menu to compact below the narrow breakpoint, and locks the app back to
/// the user tiles after a period without keyboard/mouse/touch input (LOGIN-POS-SECURITY §3.2).
/// </summary>
public partial class AppShellView
{
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(15);
    private readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private DateTime _lastInput = DateTime.UtcNow;

    public AppShellView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            InputManager.Current.PreProcessInput += OnAnyInput;
            _idleTimer.Tick += OnIdleTick;
            _idleTimer.Start();
        };
        Unloaded += (_, _) =>
        {
            InputManager.Current.PreProcessInput -= OnAnyInput;
            _idleTimer.Tick -= OnIdleTick;
            _idleTimer.Stop();
        };
    }

    private AppShellViewModel? ViewModel => DataContext as AppShellViewModel;

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            vm.IsCompact = e.NewSize.Width < (double)FindResource("Breakpoint.Narrow");
        }
    }

    private void OnSidebarDrag(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            vm.SidebarWidth += e.HorizontalChange;
        }
    }

    private void OnSidebarDragDone(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) =>
        ViewModel?.SaveSidebarWidth();

    private void OnAnyInput(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is MouseEventArgs or KeyboardEventArgs or TouchEventArgs or StylusEventArgs)
        {
            _lastInput = DateTime.UtcNow;
        }
    }

    private void OnIdleTick(object? sender, EventArgs e)
    {
        if (DateTime.UtcNow - _lastInput > IdleLimit)
        {
            _idleTimer.Stop();
            ViewModel?.SwitchUser();
        }
    }
}

/// <summary>true → Collapsed, false → Visible.</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Localization key → text (for data-bound keys, e.g. menu entries).</summary>
public sealed class LocKeyConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string key ? LocalizationManager.Instance[key] : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>true → false.</summary>
public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}
