using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Shell;

namespace ErpPos.Desktop.Pages;

/// <summary>Menu entry "Point of sale": opens (or brings back) the full-screen POS window.</summary>
public sealed partial class PosLauncherViewModel(PosWindowService pos) : ObservableObject, IPageActivated
{
    public void OnActivated() => pos.Open();

    [RelayCommand]
    private void Open() => pos.Open();
}

public partial class PosLauncherView
{
    public PosLauncherView() => InitializeComponent();
}
