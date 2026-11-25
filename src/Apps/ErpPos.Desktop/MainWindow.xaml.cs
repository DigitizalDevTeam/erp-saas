using ErpPos.Desktop.Shell;
using Wpf.Ui.Controls;

namespace ErpPos.Desktop;

public partial class MainWindow : FluentWindow
{
    public MainWindow(ShellViewModel shell)
    {
        DataContext = shell;
        InitializeComponent();
    }
}
