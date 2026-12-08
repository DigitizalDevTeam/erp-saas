using System.Windows;
using System.Windows.Threading;
using ErpPos.Desktop.Pages;

namespace ErpPos.Desktop.Services;

/// <summary>
/// After login, opens the screen this PC is set up for (Retail POS, Restaurant POS or the production
/// screen), full screen. The admin menu stays behind it in the main window, so a manager can still
/// reach it; a PC set to <see cref="DeviceScreens.Menu"/> just shows the menu.
/// </summary>
public sealed class DeviceScreenLauncher(DeviceConfigStore config, PosWindowService pos, KitchenWindowService kitchen)
{
    public string Screen => DeviceScreens.All.Contains(config.Current.Screen) ? config.Current.Screen : DeviceScreens.Menu;

    public void OpenForThisPc()
    {
        Action? open = Screen switch
        {
            DeviceScreens.Retail => () => pos.Open(0),
            DeviceScreens.Restaurant => () => pos.Open(1),
            DeviceScreens.Production => kitchen.Open,
            _ => null,
        };

        if (open is not null)
        {
            // After the shell has been shown, so the window opens on top of it.
            Application.Current.Dispatcher.BeginInvoke(open, DispatcherPriority.Background);
        }
    }

    public void Save(string screen)
    {
        config.Current.Screen = DeviceScreens.All.Contains(screen) ? screen : DeviceScreens.Menu;
        config.Save();
    }
}
