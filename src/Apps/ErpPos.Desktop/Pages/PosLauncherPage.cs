using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Shell;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Menu entries "POS" (retail) and "Restaurant POS": open (or bring back) the full-screen POS window
/// in that mode. The menu passes the mode through <see cref="INavTarget.Go"/> right after activation,
/// so the window opens once the mode is known.
/// </summary>
public sealed partial class PosLauncherViewModel(PosWindowService pos) : ObservableObject, IPageActivated, INavTarget
{
    private int? _mode;

    public void OnActivated() =>
        System.Windows.Application.Current.Dispatcher.BeginInvoke(() => pos.Open(_mode), System.Windows.Threading.DispatcherPriority.Background);

    /// <param name="tab">0 retail, 1 restaurant.</param>
    public void Go(int tab) => _mode = tab;

    [RelayCommand]
    private void Open() => pos.Open(_mode);
}

public partial class PosLauncherView
{
    public PosLauncherView() => InitializeComponent();
}
