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

    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length == 1 && char.IsAsciiDigit(e.Text[0]))
        {
            ViewModel?.DigitCommand.Execute(e.Text);
            e.Handled = true;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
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

public partial class HomeView
{
    public HomeView() => InitializeComponent();
}
