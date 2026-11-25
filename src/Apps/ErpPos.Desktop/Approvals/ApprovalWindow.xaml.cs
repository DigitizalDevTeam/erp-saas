using System.Windows.Input;
using Wpf.Ui.Controls;

namespace ErpPos.Desktop.Approvals;

/// <summary>Manager approval dialog. The PIN can be typed on a keyboard or the pad; Enter approves, Esc cancels.</summary>
public partial class ApprovalWindow : FluentWindow
{
    public ApprovalWindow() => InitializeComponent();

    private ApprovalViewModel? ViewModel => DataContext as ApprovalViewModel;

    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        // Digits go to the PIN unless the reason box has focus.
        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox)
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
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            vm.CancelCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && vm.ApproveCommand.CanExecute(null))
        {
            vm.ApproveCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Back && Keyboard.FocusedElement is not System.Windows.Controls.TextBox)
        {
            vm.BackspaceCommand.Execute(null);
            e.Handled = true;
        }
    }
}
