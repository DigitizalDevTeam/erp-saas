using System.Windows;
using System.Windows.Input;

namespace ErpPos.Desktop.Login;

/// <summary>Lets the PIN be typed on a physical keyboard too: digits, Backspace, Enter.</summary>
public partial class LoginView
{
    public LoginView()
    {
        InitializeComponent();
        Loaded += (_, _) => Focus();
    }

    private LoginViewModel? ViewModel => DataContext as LoginViewModel;

    /// <summary>Keys typed into the e-mail or password box belong to that box, not the PIN pad.</summary>
    private static bool IsTyping(RoutedEventArgs e) =>
        e.OriginalSource is System.Windows.Controls.TextBox or System.Windows.Controls.PasswordBox; // WPF-UI's PasswordBox is a TextBox

    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (IsTyping(e) || ViewModel is not { ShowPinPad: true })
        {
            return;
        }

        if (e.Text.Length == 1 && char.IsAsciiDigit(e.Text[0]))
        {
            ViewModel?.DigitCommand.Execute(e.Text);
            e.Handled = true;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm || IsTyping(e) || !vm.ShowPinPad)
        {
            return;
        }

        if (e.Key == Key.Back)
        {
            vm.BackspaceCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && vm.SubmitCommand.CanExecute(null))
        {
            vm.SubmitCommand.Execute(null);
            e.Handled = true;
        }
    }
}
