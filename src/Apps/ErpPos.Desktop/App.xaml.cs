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

    /// <summary>App services, for the few UI pieces created by XAML instead of DI (e.g. the language switcher).</summary>
    public static IServiceProvider? Services { get; private set; }

    private static readonly string LogFile = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ErpPos", "logs", "desktop.log");

    private static bool _errorShowing;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // A shop app must not close silently: log any unexpected error and keep running.
        DispatcherUnhandledException += (_, args) =>
        {
            WriteLog(args.Exception);
            args.Handled = true;

            // The message box pumps messages, so a page that keeps failing (e.g. while it renders) would stack
            // one box per failure: show one at a time and only log the repeats.
            if (_errorShowing)
            {
                return;
            }

            _errorShowing = true;
            try
            {
                System.Windows.MessageBox.Show(
                    LocalizationManager.Instance["Common_Error"] + "\n\n" + args.Exception.Message,
                    "ERPPOS", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _errorShowing = false;
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            WriteLog(args.Exception);
            args.SetObserved();
        };

        _host = Host.CreateDefaultBuilder(e.Args)
            .ConfigureServices(services =>
            {
                services.AddSingleton<DeviceConfigStore>();
                services.AddSingleton<ShellViewModel>();
                services.AddSingleton<IServerDiscovery, ServerDiscoveryClient>();
                // Searching for a server: no pin yet (any server certificate is accepted; pairing proves it).
                services.AddHttpClient<HubApiClient>(c => c.Timeout = TimeSpan.FromSeconds(3))
                    .ConfigurePrimaryHttpMessageHandler(() => new PinnedServer(() => null).CreateHandler());
                services.AddSingleton(sp => new PinnedServer(() => sp.GetRequiredService<DeviceConfigStore>().Current.ServerFingerprint));
                services.AddSingleton<Printing.DocumentPrinter>();
                services.AddSingleton(sp => new IdentityApi(
                    new System.Net.Http.HttpClient(sp.GetRequiredService<PinnedServer>().CreateHandler()) { Timeout = TimeSpan.FromSeconds(10) },
                    sp.GetRequiredService<DeviceConfigStore>(),
                    sp.GetRequiredService<PinnedServer>()));

                services.AddTransient<FirstRunViewModel>();
                services.AddTransient<SetupViewModel>();
                services.AddTransient<RecoveryKeyViewModel>();
                services.AddTransient<LoginViewModel>();
                services.AddTransient<AppShellViewModel>();
                services.AddTransient<Pages.DashboardViewModel>();
                services.AddTransient<Pages.ServerSettingsViewModel>();
                services.AddTransient<Pages.UsersViewModel>();
                services.AddTransient<Pages.RolesViewModel>();
                services.AddTransient<Pages.SettingsViewModel>();
                services.AddTransient<Pages.AuditViewModel>();
                services.AddTransient<Pages.EmployeesViewModel>();
                services.AddTransient<Pages.PayrollViewModel>();
                services.AddTransient<Pages.TimeViewModel>();
                services.AddTransient<Pages.BackupsViewModel>();
                services.AddTransient<Pages.ProductsViewModel>();
                services.AddSingleton<Pages.RestaurantViewModel>();
                services.AddSingleton<Pages.PosViewModel>(); // one per PC: the cart and parked carts survive leaving the page
                services.AddSingleton<Pages.PosWindowService>();
                services.AddTransient<Pages.PosLauncherViewModel>();
                services.AddSingleton<Pages.KitchenViewModel>();
                services.AddSingleton<Pages.KitchenWindowService>();
                services.AddTransient<Pages.KitchenLauncherViewModel>();
                services.AddTransient<Pages.ProductionViewModel>();
                services.AddTransient<Pages.PosSetupViewModel>();
                services.AddTransient<Pages.PosShiftsViewModel>();
                services.AddTransient<Pages.RestaurantReportsViewModel>();
                services.AddTransient<Pages.CostControlViewModel>();
                services.AddTransient<Pages.DailySpecialsViewModel>();
                services.AddTransient<Pages.BuffetViewModel>();
                services.AddTransient<Pages.PrintBarcodeViewModel>();
                services.AddTransient<Pages.FixedAssetsViewModel>();
                services.AddTransient<Pages.BillingContractsViewModel>();
                services.AddTransient<Pages.PaymentsViewModel>();
                services.AddTransient<Pages.CostCentresViewModel>();
                services.AddTransient<Pages.SalesDocsViewModel>();
                services.AddTransient<Pages.PurchasesViewModel>();
                services.AddTransient<Pages.InvoicesViewModel>();
                services.AddTransient<Pages.TreasuryViewModel>();
                services.AddTransient<Pages.AccountingViewModel>();
                services.AddTransient<Pages.InventorySetupViewModel>();
                services.AddTransient<Pages.StockViewModel>();
                services.AddSingleton<Services.LiveConnection>();
                services.AddSingleton<Approvals.ApprovalPrompt>();
                services.AddTransient<ChangePinViewModel>();
                services.AddTransient<RecoverPinViewModel>();
                services.AddTransient<Pairing.PairingViewModel>();
                Shell.Menu.Register(services);
                services.AddSingleton<MainWindow>();
            })
            .Build();

        await _host.StartAsync().ConfigureAwait(true);
        Services = _host.Services;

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

    private static void WriteLog(Exception exception)
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LogFile)!);
            System.IO.File.AppendAllText(LogFile, $"{DateTime.Now:O} {exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (System.IO.IOException)
        {
            // logging must never crash the app
        }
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
