using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

namespace ErpPos.Desktop.Shell;

/// <summary>
/// An input with its label above it, like the erp-saas forms (<c>&lt;label&gt;</c> + <c>.form-control</c>).
/// Usage: <c>&lt;shell:Field Label="{loc:Loc X}"&gt;&lt;ui:TextBox … /&gt;&lt;/shell:Field&gt;</c>.
/// </summary>
public sealed class Field : ContentControl
{
    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(Field), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IsRequiredProperty =
        DependencyProperty.Register(nameof(IsRequired), typeof(bool), typeof(Field), new PropertyMetadata(false));

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>Shows a red * after the label (erp-saas required fields).</summary>
    public bool IsRequired
    {
        get => (bool)GetValue(IsRequiredProperty);
        set => SetValue(IsRequiredProperty, value);
    }
}

/// <summary>
/// Holds a page's add / edit form. It never shows on the page: <see cref="Open"/> moves the form into its own
/// window (erp-saas modal) with Save / Cancel (and Delete when editing). Save runs <see cref="SaveCommand"/>;
/// the window closes when the save did not end in an error (<see cref="HasError"/>).
/// Open it from a button (<see cref="Form.OpensProperty"/>) or a list's double-click (<see cref="Form.EditsProperty"/>).
/// </summary>
public sealed class FormHost : ContentControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(FormHost), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SaveCommandProperty =
        DependencyProperty.Register(nameof(SaveCommand), typeof(ICommand), typeof(FormHost));

    public static readonly DependencyProperty DeleteCommandProperty =
        DependencyProperty.Register(nameof(DeleteCommand), typeof(ICommand), typeof(FormHost));

    public static readonly DependencyProperty HasErrorProperty =
        DependencyProperty.Register(nameof(HasError), typeof(bool), typeof(FormHost));

    public static readonly DependencyProperty MessageProperty =
        DependencyProperty.Register(nameof(Message), typeof(string), typeof(FormHost));

    public static readonly DependencyProperty FormWidthProperty =
        DependencyProperty.Register(nameof(FormWidth), typeof(double), typeof(FormHost), new PropertyMetadata(640d));

    public static readonly DependencyProperty SaveTextProperty =
        DependencyProperty.Register(nameof(SaveText), typeof(string), typeof(FormHost));

    public static readonly DependencyProperty AltCommandProperty =
        DependencyProperty.Register(nameof(AltCommand), typeof(ICommand), typeof(FormHost));

    public static readonly DependencyProperty AltTextProperty =
        DependencyProperty.Register(nameof(AltText), typeof(string), typeof(FormHost));

    /// <summary>Optional second action next to Save (e.g. Reject beside Approve); closes the window like Save.</summary>
    public ICommand? AltCommand
    {
        get => (ICommand?)GetValue(AltCommandProperty);
        set => SetValue(AltCommandProperty, value);
    }

    public string? AltText
    {
        get => (string?)GetValue(AltTextProperty);
        set => SetValue(AltTextProperty, value);
    }

    public FormHost()
    {
        Visibility = Visibility.Collapsed;
        // Every page reports through Message / MessageIsError; bound by default (a page may still set its own).
        SetBinding(HasErrorProperty, new Binding("MessageIsError"));
        SetBinding(MessageProperty, new Binding("Message"));
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public ICommand? SaveCommand
    {
        get => (ICommand?)GetValue(SaveCommandProperty);
        set => SetValue(SaveCommandProperty, value);
    }

    /// <summary>Optional: shows a Delete button when the window was opened to edit.</summary>
    public ICommand? DeleteCommand
    {
        get => (ICommand?)GetValue(DeleteCommandProperty);
        set => SetValue(DeleteCommandProperty, value);
    }

    /// <summary>The page's "last message was an error" flag (usually MessageIsError).</summary>
    public bool HasError
    {
        get => (bool)GetValue(HasErrorProperty);
        set => SetValue(HasErrorProperty, value);
    }

    /// <summary>The page's message, shown in the window after a failed save.</summary>
    public string? Message
    {
        get => (string?)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public double FormWidth
    {
        get => (double)GetValue(FormWidthProperty);
        set => SetValue(FormWidthProperty, value);
    }

    /// <summary>Text of the save button (default "Save").</summary>
    public string? SaveText
    {
        get => (string?)GetValue(SaveTextProperty);
        set => SetValue(SaveTextProperty, value);
    }

    public static readonly DependencyProperty PerItemProperty =
        DependencyProperty.Register(nameof(PerItem), typeof(bool), typeof(FormHost));

    public static readonly DependencyProperty NewItemsProperty =
        DependencyProperty.Register(nameof(NewItems), typeof(System.Collections.IList), typeof(FormHost));

    /// <summary>
    /// The form edits one row of a list (setup lists): the window's fields bind to the row (ContentTemplate) and the
    /// commands get the row as their parameter. Otherwise the form binds to the page (its selection loads the fields).
    /// </summary>
    public bool PerItem
    {
        get => (bool)GetValue(PerItemProperty);
        set => SetValue(PerItemProperty, value);
    }

    /// <summary>With <see cref="PerItem"/>: the list "Create" adds to; the window opens on the row it added (the last).</summary>
    public System.Collections.IList? NewItems
    {
        get => (System.Collections.IList?)GetValue(NewItemsProperty);
        set => SetValue(NewItemsProperty, value);
    }

    public static readonly DependencyProperty SelectedItemProperty =
        DependencyProperty.Register(nameof(SelectedItem), typeof(object), typeof(FormHost));

    /// <summary>With <see cref="PerItem"/>: the row the toolbar "Edit" opens (bind to the list's selection).</summary>
    public object? SelectedItem
    {
        get => GetValue(SelectedItemProperty);
        set => SetValue(SelectedItemProperty, value);
    }

    private FormWindow? _window;
    private object? _item;

    /// <summary>Shows the form in a modal window; <paramref name="editing"/> shows Delete.</summary>
    public void Open(bool editing, object? item = null)
    {
        if (PerItem)
        {
            item ??= editing ? SelectedItem : NewItems is { Count: > 0 } list ? list[list.Count - 1] : null;
            if (item is null)
            {
                return;
            }
        }
        else
        {
            item = null;
        }

        if (_window is not null)
        {
            return;
        }

        // Inline content is moved into the window and back; a ContentTemplate (fields shared by several forms) is
        // built fresh each time.
        var inline = Content as UIElement;
        UIElement? form = inline ?? (ContentTemplate is { } template ? new ContentPresenter { ContentTemplate = template, Content = item ?? DataContext } : null);
        if (form is null)
        {
            return;
        }

        if (inline is not null)
        {
            Content = null;
        }

        _window = new FormWindow(this, form, editing) { Owner = Window.GetWindow(this), DataContext = item ?? DataContext };
        _item = item;
        try
        {
            _window.ShowDialog();
        }
        finally
        {
            _window.Detach();
            _window = null;
            _item = null;
            if (inline is not null)
            {
                Content = inline;
            }
        }
    }

    /// <summary>Runs the save; true when the window may close.</summary>
    internal Task<bool> SaveAsync() => RunAsync(SaveCommand);

    internal Task<bool> DeleteAsync() => RunAsync(DeleteCommand);

    internal Task<bool> AltAsync() => RunAsync(AltCommand);

    private async Task<bool> RunAsync(ICommand? command)
    {
        switch (command)
        {
            case IAsyncRelayCommand async:
                await async.ExecuteAsync(_item).ConfigureAwait(true);
                break;
            case { } plain when plain.CanExecute(_item):
                plain.Execute(_item);
                break;
            default:
                return false;
        }

        return !HasError;
    }
}

/// <summary>Attached properties that open a <see cref="FormHost"/>.</summary>
public static class Form
{
    /// <summary>On a button: after its command ran (e.g. "New" clearing the fields), open this form to add.</summary>
    public static readonly DependencyProperty OpensProperty =
        DependencyProperty.RegisterAttached("Opens", typeof(FormHost), typeof(Form), new PropertyMetadata(null, OnOpensChanged));

    /// <summary>On a button: open this form to edit the selected row (with Delete).</summary>
    public static readonly DependencyProperty EditsProperty =
        DependencyProperty.RegisterAttached("Edits", typeof(FormHost), typeof(Form), new PropertyMetadata(null, OnEditsChanged));

    /// <summary>On a list / DataGrid: double-clicking a row opens this form to edit it.</summary>
    public static readonly DependencyProperty EditOnDoubleClickProperty =
        DependencyProperty.RegisterAttached("EditOnDoubleClick", typeof(FormHost), typeof(Form), new PropertyMetadata(null, OnDoubleClickChanged));

    public static FormHost? GetOpens(DependencyObject d) => (FormHost?)d.GetValue(OpensProperty);

    public static void SetOpens(DependencyObject d, FormHost? value) => d.SetValue(OpensProperty, value);

    public static FormHost? GetEdits(DependencyObject d) => (FormHost?)d.GetValue(EditsProperty);

    public static void SetEdits(DependencyObject d, FormHost? value) => d.SetValue(EditsProperty, value);

    public static FormHost? GetEditOnDoubleClick(DependencyObject d) => (FormHost?)d.GetValue(EditOnDoubleClickProperty);

    public static void SetEditOnDoubleClick(DependencyObject d, FormHost? value) => d.SetValue(EditOnDoubleClickProperty, value);

    private static void OnOpensChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ButtonBase b)
        {
            b.Click -= OpenNew;
            b.Click += OpenNew;
        }
    }

    private static void OnEditsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ButtonBase b)
        {
            b.Click -= OpenEdit;
            b.Click += OpenEdit;
        }
    }

    private static void OnDoubleClickChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Control c)
        {
            c.MouseDoubleClick -= OnDoubleClick;
            c.MouseDoubleClick += OnDoubleClick;
        }
    }

    // Click fires before the button's command; open after it so "New" has cleared the fields first.
    private static void OpenNew(object sender, RoutedEventArgs e)
    {
        if (sender is DependencyObject d && GetOpens(d) is { } host)
        {
            host.Dispatcher.BeginInvoke(() => host.Open(editing: false));
        }
    }

    private static void OpenEdit(object sender, RoutedEventArgs e)
    {
        if (sender is DependencyObject d && GetEdits(d) is { } host)
        {
            host.Dispatcher.BeginInvoke(() => host.Open(editing: true, (sender as FrameworkElement)?.DataContext is { } row && row != host.DataContext ? row : null));
        }
    }

    private static void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Only a double-click on a row (not on the title row or the scroll bar).
        if (sender is DependencyObject d && GetEditOnDoubleClick(d) is { } host
            && e.OriginalSource is DependencyObject source && FindRow(source) is { } row)
        {
            host.Dispatcher.BeginInvoke(() => host.Open(editing: true, row.DataContext));
        }
    }

    private static FrameworkElement? FindRow(DependencyObject? node)
    {
        for (; node is not null; node = node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                 ? System.Windows.Media.VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is DataGridRow or ListBoxItem or ListViewItem)
            {
                return (FrameworkElement)node;
            }

            if (node is DataGridColumnHeader or ScrollBar)
            {
                return null;
            }
        }

        return null;
    }
}

/// <summary>null → false, anything else → true (enable "Edit" only with a selected row).</summary>
public sealed class NotNullConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
