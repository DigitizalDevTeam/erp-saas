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
                services.AddSingleton<Pages.KitchenViewModel>();
                services.AddSingleton<Pages.KitchenWindowService>();
                services.AddTransient<Pages.KitchenLauncherViewModel>();
                services.AddTransient<Pages.ProductionViewModel>();
                services.AddTransient<Pages.PosSetupViewModel>();
                services.AddTransient<Pages.PosShiftsViewModel>();
                services.AddTransient<Pages.SalesDocsViewModel>();
                services.AddTransient<Pages.PurchasesViewModel>();
                services.AddTransient<Pages.InvoicesViewModel>();

                // POS menu, as in the erp-saas sidebar: Retail POS ▸, Restaurant POS ▸, Kitchen Production ▸,
                // then POS Shifts, EOD Report, Branch Sales Targets, Print Settings. Entries point at a page (and tab).
                void Pos(string key, Wpf.Ui.Controls.SymbolRegular icon, Type page, int order, string? permission,
                    string? parent = null, int? tab = null, string? role = null) =>
                    services.AddSingleton(new NavItem(key, icon, page, role, order, RequiredPermission: permission, Group: NavGroups.Pos, Parent: parent, Tab: tab));
                const string retail = "Nav_RetailPos", restaurant = "Nav_RestaurantPos", kitchen = "Nav_KitchenProduction";
                var sell = ErpPos.Sales.Contracts.SalesPermissions.Sell;
                var setup = ErpPos.Sales.Contracts.SalesPermissions.Setup;
                var shifts = ErpPos.Sales.Contracts.SalesPermissions.ShiftClose;
                var stock = ErpPos.Inventory.Contracts.StockPermissions.View;
                var production = ErpPos.Inventory.Contracts.ProductionPermissions.Manage;
                services.AddSingleton(NavItem.Header(retail, Wpf.Ui.Controls.SymbolRegular.Cart24, NavGroups.Pos, 10));
                Pos("Nav_Pos", Wpf.Ui.Controls.SymbolRegular.Cart24, typeof(Pages.PosLauncherViewModel), 1, sell, retail, tab: 0);
                Pos("Nav_PosBalances", Wpf.Ui.Controls.SymbolRegular.Wallet24, typeof(Pages.TreasuryViewModel), 2,
                    ErpPos.Treasury.Contracts.TreasuryPermissions.View, retail, tab: 0);

                services.AddSingleton(NavItem.Header(restaurant, Wpf.Ui.Controls.SymbolRegular.FoodChickenLeg24, NavGroups.Pos, 20));
                Pos("Nav_RestaurantPosOpen", Wpf.Ui.Controls.SymbolRegular.Food24, typeof(Pages.PosLauncherViewModel), 1, sell, restaurant, tab: 1);
                Pos("Nav_Kitchen", Wpf.Ui.Controls.SymbolRegular.FoodChickenLeg24, typeof(Pages.KitchenLauncherViewModel), 2,
                    ErpPos.Sales.Contracts.RestaurantPermissions.ProductionScreen, restaurant);
                Pos("Nav_PosAreasTables", Wpf.Ui.Controls.SymbolRegular.Table24, typeof(Pages.PosSetupViewModel), 3, setup, restaurant, tab: 2);
                Pos("Nav_Layout", Wpf.Ui.Controls.SymbolRegular.Grid24, typeof(Pages.PosSetupViewModel), 4, setup, restaurant, tab: 3);
                Pos("Nav_KitchenPrinters", Wpf.Ui.Controls.SymbolRegular.Print24, typeof(Pages.SettingsViewModel), 5, null, restaurant, tab: 4, role: "admin");
                Pos("Nav_DaySummary", Wpf.Ui.Controls.SymbolRegular.CalendarCheckmark24, typeof(Pages.PosShiftsViewModel), 6, shifts, restaurant, tab: 1);
                Pos("Nav_PosAudit", Wpf.Ui.Controls.SymbolRegular.History24, typeof(Pages.InvoicesViewModel), 7, shifts, restaurant, tab: 1);
                Pos("Nav_MinStock", Wpf.Ui.Controls.SymbolRegular.BoxDismiss24, typeof(Pages.StockViewModel), 8, stock, restaurant, tab: 5);
                Pos("Nav_RestaurantSettings", Wpf.Ui.Controls.SymbolRegular.Options24, typeof(Pages.PosSetupViewModel), 9, setup, restaurant, tab: 4);

                services.AddSingleton(NavItem.Header(kitchen, Wpf.Ui.Controls.SymbolRegular.FoodPizza24, NavGroups.Pos, 30));
                Pos("Nav_Recipes", Wpf.Ui.Controls.SymbolRegular.Book24, typeof(Pages.ProductsViewModel), 1,
                    ErpPos.Inventory.Contracts.InventoryPermissions.ProductsView, kitchen, tab: 4);
                Pos("Nav_ProductionOrders", Wpf.Ui.Controls.SymbolRegular.TaskListLtr24, typeof(Pages.ProductionViewModel), 2, production, kitchen, tab: 0);
                Pos("Nav_KitchenStock", Wpf.Ui.Controls.SymbolRegular.BoxMultiple24, typeof(Pages.StockViewModel), 3, stock, kitchen, tab: 0);
                Pos("Nav_ProductionPlans", Wpf.Ui.Controls.SymbolRegular.CalendarLtr24, typeof(Pages.ProductionViewModel), 4, production, kitchen, tab: 1);
                Pos("Nav_Requisitions", Wpf.Ui.Controls.SymbolRegular.ArrowSwap24, typeof(Pages.StockViewModel), 5, stock, kitchen, tab: 2);
                Pos("Nav_Losses", Wpf.Ui.Controls.SymbolRegular.Delete24, typeof(Pages.StockViewModel), 8, stock, kitchen, tab: 4);
                Pos("Nav_KitchenReports", Wpf.Ui.Controls.SymbolRegular.DataBarVertical24, typeof(Pages.ProductionViewModel), 10, production, kitchen, tab: 2);

                Pos("Nav_PosShifts", Wpf.Ui.Controls.SymbolRegular.Clock24, typeof(Pages.PosShiftsViewModel), 40, shifts, tab: 0);
                Pos("Nav_EodReport", Wpf.Ui.Controls.SymbolRegular.DocumentCheckmark24, typeof(Pages.PosShiftsViewModel), 50, shifts, tab: 1);
                Pos("Nav_SalesTargets", Wpf.Ui.Controls.SymbolRegular.Target24, typeof(Pages.SalesDocsViewModel), 60,
                    ErpPos.Sales.Contracts.SalesDocPermissions.View, tab: 3);
                Pos("Nav_PrintSettings", Wpf.Ui.Controls.SymbolRegular.PrintAdd24, typeof(Pages.SettingsViewModel), 70, null, tab: 4, role: "admin");
                // POS setup (payment methods, tills) has no place in the erp-saas POS menu: it sits with the settings.
                services.AddSingleton(new NavItem("Nav_PosSetup", Wpf.Ui.Controls.SymbolRegular.Options24, typeof(Pages.PosSetupViewModel),
                    Order: 15, RequiredPermission: setup, Group: NavGroups.Settings, Tab: 0));

                services.AddSingleton(new NavItem(
                    "Nav_SalesDocs", Wpf.Ui.Controls.SymbolRegular.DocumentText24, typeof(Pages.SalesDocsViewModel),
                    Order: 20, RequiredPermission: ErpPos.Sales.Contracts.SalesDocPermissions.View, Group: NavGroups.Accounting));
                services.AddSingleton(new NavItem(
                    "Nav_Invoices", Wpf.Ui.Controls.SymbolRegular.ReceiptMoney24, typeof(Pages.InvoicesViewModel),
                    Order: 25, RequiredPermission: ErpPos.Sales.Contracts.SalesPermissions.CustomersView, Group: NavGroups.Accounting));
                services.AddSingleton(new NavItem(
                    "Nav_Purchases", Wpf.Ui.Controls.SymbolRegular.BoxArrowLeft24, typeof(Pages.PurchasesViewModel),
                    Order: 30, RequiredPermission: ErpPos.Purchases.Contracts.PurchasesPermissions.View, Group: NavGroups.Accounting));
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
