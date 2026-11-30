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
                services.AddTransient<Pages.BackupsViewModel>();
                services.AddTransient<Pages.ProductsViewModel>();
                services.AddSingleton<Pages.RestaurantViewModel>();
                services.AddSingleton<Pages.PosViewModel>(); // one per PC: the cart and parked carts survive leaving the page
                services.AddSingleton<Pages.PosWindowService>();
                services.AddTransient<Pages.PosLauncherViewModel>();
                services.AddSingleton(new NavItem(
                    "Nav_Pos", Wpf.Ui.Controls.SymbolRegular.Cart24, typeof(Pages.PosLauncherViewModel),
                    Order: 10, RequiredPermission: ErpPos.Sales.Contracts.SalesPermissions.Sell, Group: NavGroups.Pos));
                services.AddSingleton<Pages.KitchenViewModel>();
                services.AddSingleton<Pages.KitchenWindowService>();
                services.AddTransient<Pages.KitchenLauncherViewModel>();
                services.AddSingleton(new NavItem(
                    "Nav_Kitchen", Wpf.Ui.Controls.SymbolRegular.FoodChickenLeg24, typeof(Pages.KitchenLauncherViewModel),
                    Order: 20, RequiredPermission: ErpPos.Sales.Contracts.RestaurantPermissions.ProductionScreen, Group: NavGroups.Pos));
                services.AddTransient<Pages.ProductionViewModel>();
                services.AddSingleton(new NavItem(
                    "Nav_Production", Wpf.Ui.Controls.SymbolRegular.FoodPizza24, typeof(Pages.ProductionViewModel),
                    Order: 50, RequiredPermission: ErpPos.Inventory.Contracts.ProductionPermissions.Manage, Group: NavGroups.Pos));
                services.AddTransient<Pages.PosSetupViewModel>();
                services.AddSingleton(new NavItem(
                    "Nav_PosSetup", Wpf.Ui.Controls.SymbolRegular.Options24, typeof(Pages.PosSetupViewModel),
                    Order: 30, RequiredPermission: ErpPos.Sales.Contracts.SalesPermissions.Setup, Group: NavGroups.Pos));
                services.AddTransient<Pages.SalesDocsViewModel>();
                services.AddSingleton(new NavItem(
                    "Nav_SalesDocs", Wpf.Ui.Controls.SymbolRegular.DocumentText24, typeof(Pages.SalesDocsViewModel),
                    Order: 20, RequiredPermission: ErpPos.Sales.Contracts.SalesDocPermissions.View, Group: NavGroups.Accounting));
                services.AddTransient<Pages.PurchasesViewModel>();
                services.AddSingleton(new NavItem(
                    "Nav_Purchases", Wpf.Ui.Controls.SymbolRegular.BoxArrowLeft24, typeof(Pages.PurchasesViewModel),
                    Order: 30, RequiredPermission: ErpPos.Purchases.Contracts.PurchasesPermissions.View, Group: NavGroups.Accounting));
                services.AddTransient<Pages.InvoicesViewModel>();
                services.AddSingleton(new NavItem(
                    "Nav_Invoices", Wpf.Ui.Controls.SymbolRegular.DocumentText24, typeof(Pages.InvoicesViewModel),
                    Order: 40, RequiredPermission: ErpPos.Sales.Contracts.SalesPermissions.CustomersView, Group: NavGroups.Pos));
                services.AddTransient<Pages.TreasuryViewModel>();
                services.AddSingleton(new NavItem(
                    "Nav_Treasury", Wpf.Ui.Controls.SymbolRegular.BuildingBank24, typeof(Pages.TreasuryViewModel),
                    Order: 10, RequiredPermission: ErpPos.Treasury.Contracts.TreasuryPermissions.View, Group: NavGroups.Accounting));
                services.AddTransient<Pages.AccountingViewModel>();
                services.AddSingleton(new NavItem(
                    "Nav_Accounting", Wpf.Ui.Controls.SymbolRegular.BookNumber24, typeof(Pages.AccountingViewModel),
                    Order: 40, RequiredPermission: ErpPos.Accounting.Contracts.AccountingPermissions.View, Group: NavGroups.Accounting));
                services.AddTransient<Pages.InventorySetupViewModel>();
                services.AddTransient<Pages.StockViewModel>();
                services.AddSingleton(new NavItem(
                    "Nav_Stock", Wpf.Ui.Controls.SymbolRegular.BoxMultiple24, typeof(Pages.StockViewModel),
                    Order: 20, RequiredPermission: ErpPos.Inventory.Contracts.StockPermissions.View, Group: NavGroups.Products));
                services.AddSingleton(new NavItem(
                    "Nav_Products", Wpf.Ui.Controls.SymbolRegular.Box24, typeof(Pages.ProductsViewModel),
                    Order: 30, RequiredPermission: ErpPos.Inventory.Contracts.InventoryPermissions.ProductsView, Group: NavGroups.Products));
                services.AddSingleton(new NavItem(
                    "Nav_InventorySetup", Wpf.Ui.Controls.SymbolRegular.BuildingRetailMore24, typeof(Pages.InventorySetupViewModel),
                    Order: 10, RequiredPermission: ErpPos.Inventory.Contracts.InventoryPermissions.Setup, Group: NavGroups.Products));
                services.AddSingleton(new NavItem(
                    "Nav_Backups", Wpf.Ui.Controls.SymbolRegular.ArchiveArrowBack24, typeof(Pages.BackupsViewModel),
                    Order: 30, RequiredPermission: "backup.manage", Group: NavGroups.Settings));
                services.AddSingleton(new NavItem(
                    "Nav_Employees", Wpf.Ui.Controls.SymbolRegular.PeopleTeam24, typeof(Pages.EmployeesViewModel),
                    Order: 10, RequiredPermission: ErpPos.Hrm.Contracts.HrmPermissions.View, Group: NavGroups.Hrm));
                services.AddSingleton<Services.LiveConnection>();
                services.AddSingleton(new NavItem(
                    "Nav_Audit", Wpf.Ui.Controls.SymbolRegular.History24, typeof(Pages.AuditViewModel),
                    Order: 20, RequiredPermission: "audit.view", Group: NavGroups.Settings));
                services.AddSingleton(new NavItem(
                    "Nav_Settings", Wpf.Ui.Controls.SymbolRegular.Settings24, typeof(Pages.SettingsViewModel),
                    RequiredRole: "admin", Order: 10, Group: NavGroups.Settings));
                services.AddSingleton<Approvals.ApprovalPrompt>();
                services.AddSingleton(new NavItem(
                    "Nav_Roles", Wpf.Ui.Controls.SymbolRegular.ShieldKeyhole24, typeof(Pages.RolesViewModel),
                    RequiredRole: "admin", Order: 20, Group: NavGroups.Users));
                services.AddTransient<ChangePinViewModel>();
                services.AddTransient<RecoverPinViewModel>();
                services.AddSingleton(new NavItem(
                    "Nav_Users", Wpf.Ui.Controls.SymbolRegular.People24, typeof(Pages.UsersViewModel),
                    RequiredRole: "admin", Order: 10, Group: NavGroups.Users));

                // Menu entries. Each module registers its own entries here as modules are added.
                services.AddSingleton(new NavItem(
                    "Nav_Home", Wpf.Ui.Controls.SymbolRegular.Home24, typeof(Pages.DashboardViewModel), Order: 0));
                services.AddSingleton(new NavItem(
                    "Nav_ServerDevices", Wpf.Ui.Controls.SymbolRegular.Server24, typeof(Pages.ServerSettingsViewModel),
                    RequiredRole: "admin", Order: 40, Group: NavGroups.Settings));
                services.AddTransient<Pairing.PairingViewModel>();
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
