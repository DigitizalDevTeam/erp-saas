using System.Windows;
using ErpPos.Desktop.FirstRun;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Login;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Setup;
using ErpPos.Desktop.Shell;
using ErpPos.Platform.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ErpPos.Desktop;

/// <summary>Desktop app entry: a generic host gives DI, configuration and logging to every module.</summary>
public partial class App : Application
{
    private IHost? _host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _host = Host.CreateDefaultBuilder(e.Args)
            .ConfigureServices(services =>
            {
                services.AddSingleton<DeviceConfigStore>();
                services.AddSingleton<ShellViewModel>();
                services.AddSingleton<IServerDiscovery, ServerDiscoveryClient>();
                services.AddHttpClient<HubApiClient>(c => c.Timeout = TimeSpan.FromSeconds(3));
                services.AddSingleton(sp => new IdentityApi(
                    new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) },
                    sp.GetRequiredService<DeviceConfigStore>()));

                services.AddTransient<FirstRunViewModel>();
                services.AddTransient<SetupViewModel>();
                services.AddTransient<RecoveryKeyViewModel>();
                services.AddTransient<LoginViewModel>();
                services.AddTransient<AppShellViewModel>();
                services.AddTransient<Pages.DashboardViewModel>();
                services.AddTransient<Pages.ServerSettingsViewModel>();

                // Menu entries. Each module registers its own entries here as modules are added.
                services.AddSingleton(new NavItem(
                    "Nav_Home", Wpf.Ui.Controls.SymbolRegular.Home24, typeof(Pages.DashboardViewModel), Order: 0));
                services.AddSingleton(new NavItem(
                    "Nav_ServerDevices", Wpf.Ui.Controls.SymbolRegular.Server24, typeof(Pages.ServerSettingsViewModel),
                    RequiredRole: "admin", Order: 900, InFooter: true));
                services.AddTransient<Pairing.PairingViewModel>();
                services.AddSingleton<MainWindow>();
            })
            .Build();

        await _host.StartAsync().ConfigureAwait(true);

        var config = _host.Services.GetRequiredService<DeviceConfigStore>();
        config.Load();
        LocalizationManager.Instance.SetLanguage(config.Current.Language);

        // A PC that already knows its server goes straight to the login screen.
        var shell = _host.Services.GetRequiredService<ShellViewModel>();
        if (config.Current.ServerAddress is null)
        {
            shell.Navigate<FirstRunViewModel>();
        }
        else
        {
            shell.Navigate<LoginViewModel>();
        }

        var window = _host.Services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            await _host.StopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(true);
            _host.Dispose();
        }

        base.OnExit(e);
    }
}
