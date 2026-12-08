using ErpPos.Desktop.Pages;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Controls;

namespace ErpPos.Desktop.Shell;

/// <summary>
/// The POS-only menu (POS-LAN-PLAN.md §3): the two POS screens, the production screen, shifts, and the
/// admin pages a shop needs on the LAN. Tills and production screens normally open straight into their
/// screen (device type) and never show this menu; it is for the admin on the server PC.
/// The "Setup" group (users, roles, products, POS setup) is temporary: once the Hub downloads master data
/// from erp-saas (plan phase P1) these become read-only there and leave the menu.
/// </summary>
public static class Menu
{
    private const SymbolRegular Doc = SymbolRegular.DocumentText24;

    public static void Register(IServiceCollection services)
    {
        var order = 0;

        static string Root(string group) => "NavGroup_" + group;

        void SystemMenu(string group, SymbolRegular icon) =>
            services.AddSingleton(NavItem.Header(Root(group), icon, group, ++order));

        void Header(string key, SymbolRegular icon, string group, string? parent = null) =>
            services.AddSingleton(NavItem.Header(key, icon, group, ++order, parent ?? Root(group)));

        void Item(string key, SymbolRegular icon, Type page, string group, string? permission, string? parent = null, int? tab = null, string? role = null) =>
            services.AddSingleton(new NavItem(key, icon, page, role, ++order, RequiredPermission: permission, Group: group, Parent: parent ?? Root(group), Tab: tab));

        var products = ErpPos.Inventory.Contracts.InventoryPermissions.ProductsView;
        var invSetup = ErpPos.Inventory.Contracts.InventoryPermissions.Setup;
        var sell = ErpPos.Sales.Contracts.SalesPermissions.Sell;
        var posSetup = ErpPos.Sales.Contracts.SalesPermissions.Setup;
        var shifts = ErpPos.Sales.Contracts.SalesPermissions.ShiftClose;
        var production = ErpPos.Sales.Contracts.RestaurantPermissions.ProductionScreen;

        // ---- POS ------------------------------------------------------------------------------
        const string pos = NavGroups.Pos;
        SystemMenu(pos, SymbolRegular.Layer24);
        Item("Nav_Pos", SymbolRegular.Cart24, typeof(PosLauncherViewModel), pos, sell, tab: 0);
        Item("Nav_RestaurantPosOpen", SymbolRegular.Food24, typeof(PosLauncherViewModel), pos, sell, tab: 1);
        Item("Nav_Kitchen", SymbolRegular.FoodChickenLeg24, typeof(KitchenLauncherViewModel), pos, production);
        Item("Nav_PosShifts", SymbolRegular.Clock24, typeof(PosShiftsViewModel), pos, shifts, tab: 0);
        Item("Nav_DaySummary", SymbolRegular.CalendarCheckmark24, typeof(PosShiftsViewModel), pos, shifts, tab: 1);

        // ---- Setup (temporary until master data comes from erp-saas) ------------------------
        const string setup = NavGroups.Products;
        SystemMenu(setup, SymbolRegular.BuildingRetailMore24);
        Item("Nav_Products", SymbolRegular.Box24, typeof(ProductsViewModel), setup, products, tab: -1);
        Header("Nav_InventorySetup", SymbolRegular.BuildingRetailMore24, setup);
        Item("Nav_Categories", Doc, typeof(InventorySetupViewModel), setup, invSetup, "Nav_InventorySetup", 0);
        Item("Nav_Units", Doc, typeof(InventorySetupViewModel), setup, invSetup, "Nav_InventorySetup", 1);
        Item("Nav_Warehouses", Doc, typeof(InventorySetupViewModel), setup, invSetup, "Nav_InventorySetup", 2);
        Item("Nav_Zones", Doc, typeof(InventorySetupViewModel), setup, invSetup, "Nav_InventorySetup", 3);
        Item("Nav_PosAreasTables", SymbolRegular.Table24, typeof(PosSetupViewModel), setup, posSetup, tab: 2);
        Item("Nav_Layout", SymbolRegular.Grid24, typeof(PosSetupViewModel), setup, posSetup, tab: 3);
        Item("Nav_RestaurantSettings", SymbolRegular.Options24, typeof(PosSetupViewModel), setup, posSetup, tab: 4);
        Item("Nav_PosSetup", SymbolRegular.Options24, typeof(PosSetupViewModel), setup, posSetup, tab: 0);
        Item("Nav_Users", SymbolRegular.People24, typeof(UsersViewModel), setup, null, role: "admin");
        Item("Nav_Roles", SymbolRegular.ShieldKeyhole24, typeof(RolesViewModel), setup, null, role: "admin");

        // ---- Settings -------------------------------------------------------------------------
        const string settings = NavGroups.Settings;
        SystemMenu(settings, SymbolRegular.Settings24);
        Item("Nav_ServerDevices", SymbolRegular.Server24, typeof(ServerSettingsViewModel), settings, null, role: "admin");
        Item("Nav_KitchenPrinters", SymbolRegular.Print24, typeof(SettingsViewModel), settings, null, tab: 4, role: "admin");
        Item("Nav_Settings", SymbolRegular.Settings24, typeof(SettingsViewModel), settings, null, tab: 0, role: "admin");
        Item("Nav_Backups", SymbolRegular.ArchiveArrowBack24, typeof(BackupsViewModel), settings, "backup.manage");
        Item("Nav_Audit", SymbolRegular.History24, typeof(AuditViewModel), settings, "audit.view");
    }
}
