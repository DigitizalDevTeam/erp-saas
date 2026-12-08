using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Wpf.Ui.Controls;

namespace ErpPos.Desktop.Controls;

/// <summary>
/// One row of chips (POS categories) that slides sideways, like the ERP SaaS POS category bar:
/// ‹ › arrows when the chips don't fit, mouse wheel and touch swipe scroll it, the selected chip
/// scrolls into view.
/// </summary>
public sealed class ChipSlider : Grid
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable), typeof(ChipSlider), new PropertyMetadata(null, (d, e) => ((ChipSlider)d)._list.ItemsSource = (IEnumerable?)e.NewValue));

    public static readonly DependencyProperty SelectedItemProperty = DependencyProperty.Register(
        nameof(SelectedItem), typeof(object), typeof(ChipSlider),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((ChipSlider)d).OnSelectedChanged(e.NewValue)));

    public static readonly DependencyProperty ChipStyleProperty = DependencyProperty.Register(
        nameof(ChipStyle), typeof(Style), typeof(ChipSlider), new PropertyMetadata(null, (d, e) => ((ChipSlider)d)._list.ItemContainerStyle = (Style?)e.NewValue));

    public static readonly DependencyProperty DisplayMemberPathProperty = DependencyProperty.Register(
        nameof(DisplayMemberPath), typeof(string), typeof(ChipSlider), new PropertyMetadata(string.Empty, (d, e) => ((ChipSlider)d)._list.DisplayMemberPath = (string)e.NewValue));

    private const double Step = 240;

    private readonly ListBox _list;
    private readonly Wpf.Ui.Controls.Button _previous;
    private readonly Wpf.Ui.Controls.Button _next;
    private ScrollViewer? _scroll;

    public ChipSlider()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _previous = Arrow(SymbolRegular.ChevronLeft24, "Previous", -1);
        _next = Arrow(SymbolRegular.ChevronRight24, "Next", 1);
        SetColumn(_next, 2);

        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        _list = new ListBox
        {
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            ItemsPanel = new ItemsPanelTemplate(row),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Hidden);
        ScrollViewer.SetVerticalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetPanningMode(_list, PanningMode.HorizontalOnly); // touch swipe
        ScrollViewer.SetCanContentScroll(_list, false); // smooth, by pixels
        _list.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, new Binding(nameof(SelectedItem)) { Source = this, Mode = BindingMode.TwoWay });
        _list.PreviewMouseWheel += OnWheel;
        _list.Loaded += (_, _) => Attach();
        SetColumn(_list, 1);

        Children.Add(_previous);
        Children.Add(_list);
        Children.Add(_next);
        SizeChanged += (_, _) => UpdateArrows();
    }

    public IEnumerable? ItemsSource
    {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public object? SelectedItem
    {
        get => GetValue(SelectedItemProperty);
        set => SetValue(SelectedItemProperty, value);
    }

    public Style? ChipStyle
    {
        get => (Style?)GetValue(ChipStyleProperty);
        set => SetValue(ChipStyleProperty, value);
    }

    public string DisplayMemberPath
    {
        get => (string)GetValue(DisplayMemberPathProperty);
        set => SetValue(DisplayMemberPathProperty, value);
    }

    private Wpf.Ui.Controls.Button Arrow(SymbolRegular symbol, string name, int direction)
    {
        var button = new Wpf.Ui.Controls.Button
        {
            Icon = new SymbolIcon { Symbol = symbol },
            Padding = new Thickness(8, 6, 8, 6),
            Margin = direction < 0 ? new Thickness(0, 0, 6, 6) : new Thickness(6, 0, 0, 6),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Focusable = false,
        };
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => _scroll?.ScrollToHorizontalOffset(_scroll.HorizontalOffset + (direction * Step));
        return button;
    }

    private void Attach()
    {
        if (_scroll is not null)
        {
            return;
        }

        _scroll = FindScrollViewer(_list);
        if (_scroll is not null)
        {
            _scroll.ScrollChanged += (_, _) => UpdateArrows();
        }

        UpdateArrows();
    }

    /// <summary>Mouse wheel scrolls the row sideways (it has nothing to scroll up/down).</summary>
    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (_scroll is not { ScrollableWidth: > 0 })
        {
            return; // let the page scroll
        }

        _scroll.ScrollToHorizontalOffset(_scroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void OnSelectedChanged(object? item)
    {
        if (item is not null)
        {
            _list.ScrollIntoView(item);
        }
    }

    /// <summary>Arrows only when the chips don't fit; each one only while there is more that way.</summary>
    private void UpdateArrows()
    {
        var overflow = _scroll is { ScrollableWidth: > 1 };
        _previous.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
        _next.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
        if (overflow)
        {
            _previous.IsEnabled = _scroll!.HorizontalOffset > 1;
            _next.IsEnabled = _scroll.HorizontalOffset < _scroll.ScrollableWidth - 1;
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer)
            {
                return viewer;
            }

            if (FindScrollViewer(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
