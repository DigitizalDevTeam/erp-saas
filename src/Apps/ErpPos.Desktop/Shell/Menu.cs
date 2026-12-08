using ErpPos.Desktop.Pages;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Controls;

namespace ErpPos.Desktop.Shell;

/// <summary>
/// The sidebar, laid out like the erp-saas menu: a label per system (Dashboard, HRM System, Accounting System,
/// User Management, Products System, POS System, Expense Management, Settings), dropdowns under it and
/// dropdowns inside dropdowns. Each entry opens a page, often on one tab (<see cref="NavItem.Tab"/>).
/// erp-saas entries without a screen in ERPPOS yet are left out until they exist.
/// </summary>
public static class Menu
{
    private const SymbolRegular Doc = SymbolRegular.DocumentText24;

    public static void Register(IServiceCollection services)
    {
        var order = 0;

        // Each system is a top-level dropdown (erp-saas Dashboard, HRM System, …); entries without a parent go inside it.
        static string Root(string group) => "NavGroup_" + group;

        void SystemMenu(string group, SymbolRegular icon) =>
            services.AddSingleton(NavItem.Header(Root(group), icon, group, ++order));

        void Header(string key, SymbolRegular icon, string group, string? parent = null) =>
            services.AddSingleton(NavItem.Header(key, icon, group, ++order, parent ?? Root(group)));

        void Item(string key, SymbolRegular icon, Type page, string group, string? permission, string? parent = null, int? tab = null, string? role = null) =>
            services.AddSingleton(new NavItem(key, icon, page, role, ++order, RequiredPermission: permission, Group: group, Parent: parent ?? Root(group), Tab: tab));

        var acc = ErpPos.Accounting.Contracts.AccountingPermissions.View;
        var trs = ErpPos.Treasury.Contracts.TreasuryPermissions.View;
        var stock = ErpPos.Inventory.Contracts.StockPermissions.View;
        var products = ErpPos.Inventory.Contracts.InventoryPermissions.ProductsView;
        var invSetup = ErpPos.Inventory.Contracts.InventoryPermissions.Setup;
        var production = ErpPos.Inventory.Contracts.ProductionPermissions.Manage;
        var sell = ErpPos.Sales.Contracts.SalesPermissions.Sell;
        var posSetup = ErpPos.Sales.Contracts.SalesPermissions.Setup;
        var shifts = ErpPos.Sales.Contracts.SalesPermissions.ShiftClose;
        var posInvoices = ErpPos.Sales.Contracts.SalesPermissions.CustomersView;
        var salesDocs = ErpPos.Sales.Contracts.SalesDocPermissions.View;
        var purchases = ErpPos.Purchases.Contracts.PurchasesPermissions.View;
        var hrm = ErpPos.Hrm.Contracts.HrmPermissions.View;
        var payroll = ErpPos.Hrm.Contracts.PayrollPermissions.View;
        var time = ErpPos.Hrm.Contracts.TimePermissions.View;
        var assetsView = ErpPos.Accounting.Contracts.AssetPermissions.View;

        // ---- Dashboard ------------------------------------------------------------------------
        const string g0 = NavGroups.Dashboard;
        SystemMenu(g0, SymbolRegular.Home24);
        Header("Nav_DashAccounting", SymbolRegular.BookNumber24, g0);
        Item("Nav_Overview", SymbolRegular.Home24, typeof(DashboardViewModel), g0, null, "Nav_DashAccounting");
        Header("Nav_DashAccReports", SymbolRegular.DocumentData24, g0, "Nav_DashAccounting");
        Header("Nav_DashMonthly", SymbolRegular.CalendarLtr24, g0, "Nav_DashAccReports");
        Item("Nav_VatReturn", Doc, typeof(AccountingViewModel), g0, acc, "Nav_DashMonthly", 4);
        Item("Nav_TrialBalance", Doc, typeof(AccountingViewModel), g0, acc, "Nav_DashMonthly", 0);
        Header("Nav_DashManagement", SymbolRegular.DataPie24, g0, "Nav_DashAccReports");
        Item("Nav_AccountStatement", Doc, typeof(SalesDocsViewModel), g0, salesDocs, "Nav_DashManagement", 2);
        Item("Nav_ProductStock", Doc, typeof(StockViewModel), g0, stock, "Nav_DashManagement", 0);
        Item("Nav_MinStock", Doc, typeof(StockViewModel), g0, stock, "Nav_DashManagement", 5);

        Header("Nav_DashAnalytical", SymbolRegular.DataBarVertical24, g0);
        Item("Nav_LedgerSummary", Doc, typeof(AccountingViewModel), g0, acc, "Nav_DashAnalytical", 1);
        Item("Nav_BalanceSheet", Doc, typeof(AccountingViewModel), g0, acc, "Nav_DashAnalytical", 7);
        Item("Nav_ProfitLoss", Doc, typeof(AccountingViewModel), g0, acc, "Nav_DashAnalytical", 7);
        Item("Nav_TrialBalance", Doc, typeof(AccountingViewModel), g0, acc, "Nav_DashAnalytical", 0);

        Header("Nav_CostCentres", SymbolRegular.Organization24, g0);
        Item("Nav_CcList", Doc, typeof(CostCentresViewModel), g0, acc, "Nav_CostCentres", 0);
        Item("Nav_CcBudgets", Doc, typeof(CostCentresViewModel), g0, acc, "Nav_CostCentres", 1);
        Item("Nav_CcAllocations", Doc, typeof(CostCentresViewModel), g0, acc, "Nav_CostCentres", 2);
        Item("Nav_CcReport", Doc, typeof(CostCentresViewModel), g0, acc, "Nav_CostCentres", 3);

        Header("Nav_DashTreasury", SymbolRegular.BuildingBank24, g0);
        Item("Nav_TrsAccounts", Doc, typeof(TreasuryViewModel), g0, trs, "Nav_DashTreasury", 0);
        Item("Nav_TrsStatement", Doc, typeof(TreasuryViewModel), g0, trs, "Nav_DashTreasury", 1);
        Item("Nav_TrsEntries", Doc, typeof(TreasuryViewModel), g0, trs, "Nav_DashTreasury", 2);
        Item("Nav_PaymentRequests", Doc, typeof(PaymentsViewModel), g0, trs, "Nav_DashTreasury", 0);
        Item("Nav_PaymentBatches", Doc, typeof(PaymentsViewModel), g0, trs, "Nav_DashTreasury", 1);
        Item("Nav_Advances", Doc, typeof(PaymentsViewModel), g0, trs, "Nav_DashTreasury", 2);
        Item("Nav_CashFlow", Doc, typeof(PaymentsViewModel), g0, trs, "Nav_DashTreasury", 3);
        Item("Nav_Reconciliation", Doc, typeof(AccountingViewModel), g0, acc, "Nav_DashTreasury", 8);
        Item("Nav_RecurringJournals", Doc, typeof(AccountingViewModel), g0, acc, "Nav_DashTreasury", 9);

        Header("Nav_FixedAssets", SymbolRegular.Building24, g0);
        Item("Nav_AssetRegister", Doc, typeof(FixedAssetsViewModel), g0, assetsView, "Nav_FixedAssets", 0);
        Item("Nav_Depreciation", Doc, typeof(FixedAssetsViewModel), g0, assetsView, "Nav_FixedAssets", 1);
        Item("Nav_AssetCategories", Doc, typeof(FixedAssetsViewModel), g0, assetsView, "Nav_FixedAssets", 2);
        Item("Nav_AssetLocations", Doc, typeof(FixedAssetsViewModel), g0, assetsView, "Nav_FixedAssets", 3);

        Header("Nav_DashProducts", SymbolRegular.BoxMultiple24, g0);
        Item("Nav_Overview", Doc, typeof(StockViewModel), g0, stock, "Nav_DashProducts", 0);
        Item("Nav_StoreCheck", Doc, typeof(StockViewModel), g0, stock, "Nav_DashProducts", 3);
        Item("Nav_StockTransfers", Doc, typeof(StockViewModel), g0, stock, "Nav_DashProducts", 2);
        Item("Nav_MinStock", Doc, typeof(StockViewModel), g0, stock, "Nav_DashProducts", 5);

        Header("Nav_DashHrm", SymbolRegular.PeopleTeam24, g0);
        Item("Nav_Overview", Doc, typeof(EmployeesViewModel), g0, hrm, "Nav_DashHrm", 0);
        Item("Nav_PayrollTax", Doc, typeof(PayrollViewModel), g0, payroll, "Nav_DashHrm", 2);
        Item("Nav_AttendanceReport", Doc, typeof(TimeViewModel), g0, time, "Nav_DashHrm", 3);

        Header("Nav_DashPos", SymbolRegular.Cart24, g0);
        Item("Nav_Overview", Doc, typeof(PosShiftsViewModel), g0, shifts, "Nav_DashPos", 1);
        Header("Nav_DashPosReports", SymbolRegular.DocumentData24, g0, "Nav_DashPos");
        Item("Nav_PosDailyReport", Doc, typeof(PosShiftsViewModel), g0, shifts, "Nav_DashPosReports", 0);
        Item("Nav_PosInvoices", Doc, typeof(InvoicesViewModel), g0, posInvoices, "Nav_DashPosReports", 0);
        Item("Nav_KitchenReports", Doc, typeof(ProductionViewModel), g0, production, "Nav_DashPosReports", 2);
        for (var i = 0; i < ErpPos.Sales.Contracts.RestaurantReports.All.Count; i++)
        {
            Item("RRep_" + ErpPos.Sales.Contracts.RestaurantReports.All[i], Doc, typeof(RestaurantReportsViewModel), g0, shifts, "Nav_DashPosReports", i);
        }

        // ---- HRM System -----------------------------------------------------------------------
        const string g1 = NavGroups.Hrm;
        SystemMenu(g1, SymbolRegular.Person24);
        Item("Nav_Employees", SymbolRegular.PeopleTeam24, typeof(EmployeesViewModel), g1, hrm, tab: 0);
        Header("Nav_HrmAdmin", SymbolRegular.Organization24, g1);
        Item("Nav_Departments", Doc, typeof(EmployeesViewModel), g1, hrm, "Nav_HrmAdmin", 2);
        Item("Nav_JobTitles", Doc, typeof(EmployeesViewModel), g1, hrm, "Nav_HrmAdmin", 3);
        Item("Nav_DocumentSetup", Doc, typeof(EmployeesViewModel), g1, hrm, "Nav_HrmAdmin", 4);
        Item("Nav_EmployeeDocuments", SymbolRegular.DocumentFolder24, typeof(EmployeesViewModel), g1, hrm, tab: 1);
        Header("Nav_Timesheet", SymbolRegular.CalendarClock24, g1);
        Item("Nav_Attendance", Doc, typeof(TimeViewModel), g1, time, "Nav_Timesheet", 0);
        Item("Nav_BiometricImport", Doc, typeof(TimeViewModel), g1, time, "Nav_Timesheet", 4);
        Item("Nav_Schedules", Doc, typeof(TimeViewModel), g1, time, "Nav_Timesheet", 5);
        Header("Nav_LeaveMenu", SymbolRegular.CalendarCancel24, g1);
        Item("Nav_ManageLeave", Doc, typeof(TimeViewModel), g1, time, "Nav_LeaveMenu", 1);
        Item("Nav_LeaveBalances", Doc, typeof(TimeViewModel), g1, time, "Nav_LeaveMenu", 2);
        Item("Nav_HolidaysSetup", Doc, typeof(TimeViewModel), g1, time, "Nav_LeaveMenu", 6);
        Header("Nav_Payroll", SymbolRegular.Money24, g1);
        Item("Nav_SetSalary", Doc, typeof(PayrollViewModel), g1, payroll, "Nav_Payroll", 1);
        Item("Nav_Payslips", Doc, typeof(PayrollViewModel), g1, payroll, "Nav_Payroll", 0);
        Item("Nav_PayrollTax", Doc, typeof(PayrollViewModel), g1, payroll, "Nav_Payroll", 2);
        Item("Nav_PayrollSettings", Doc, typeof(PayrollViewModel), g1, payroll, "Nav_Payroll", 3);

        // ---- Accounting System ----------------------------------------------------------------
        const string g2 = NavGroups.Accounting;
        SystemMenu(g2, SymbolRegular.Box24);
        Header("Nav_Banking", SymbolRegular.BuildingBank24, g2);
        Item("Nav_TrsAccounts", Doc, typeof(TreasuryViewModel), g2, trs, "Nav_Banking", 0);
        Item("Nav_TrsEntries", Doc, typeof(TreasuryViewModel), g2, trs, "Nav_Banking", 2);
        Item("Nav_TrsStatement", Doc, typeof(TreasuryViewModel), g2, trs, "Nav_Banking", 1);
        Item("Nav_Reconciliation", Doc, typeof(AccountingViewModel), g2, acc, "Nav_Banking", 8);

        Header("Nav_SalesMenu", SymbolRegular.DocumentText24, g2);
        Item("Nav_SalesDocs", Doc, typeof(SalesDocsViewModel), g2, salesDocs, "Nav_SalesMenu", 0);
        Item("Nav_Invoices", Doc, typeof(InvoicesViewModel), g2, posInvoices, "Nav_SalesMenu", 0);
        Item("Nav_Revenue", Doc, typeof(SalesDocsViewModel), g2, salesDocs, "Nav_SalesMenu", 1);
        Item("Nav_AccountStatement", Doc, typeof(SalesDocsViewModel), g2, salesDocs, "Nav_SalesMenu", 2);
        Item("Nav_BillingContracts", Doc, typeof(BillingContractsViewModel), g2, salesDocs, "Nav_SalesMenu", 0);
        Item("Nav_BillingUpcoming", Doc, typeof(BillingContractsViewModel), g2, salesDocs, "Nav_SalesMenu", 1);

        Header("Nav_PurchasesMenu", SymbolRegular.BoxArrowLeft24, g2);
        Item("Nav_Suppliers", Doc, typeof(PurchasesViewModel), g2, purchases, "Nav_PurchasesMenu", 1);
        Item("Nav_Purchases", Doc, typeof(PurchasesViewModel), g2, purchases, "Nav_PurchasesMenu", 0);
        Item("Nav_Expenses", Doc, typeof(PurchasesViewModel), g2, purchases, "Nav_PurchasesMenu", 2);
        Item("Nav_SupplierPayments", Doc, typeof(PurchasesViewModel), g2, purchases, "Nav_PurchasesMenu", 3);

        Header("Nav_DoubleEntry", SymbolRegular.BookNumber24, g2);
        Item("Nav_ChartOfAccounts", Doc, typeof(AccountingViewModel), g2, acc, "Nav_DoubleEntry", 5);
        Item("Nav_Journals", Doc, typeof(AccountingViewModel), g2, acc, "Nav_DoubleEntry", 2);
        Item("Nav_ManualJournal", Doc, typeof(AccountingViewModel), g2, acc, "Nav_DoubleEntry", 3);
        Item("Nav_RecurringJournals", Doc, typeof(AccountingViewModel), g2, acc, "Nav_DoubleEntry", 9);
        Item("Nav_FiscalYears", Doc, typeof(AccountingViewModel), g2, acc, "Nav_DoubleEntry", 11);
        Item("Nav_AccountMapping", Doc, typeof(AccountingViewModel), g2, acc, "Nav_DoubleEntry", 6);

        Item("Nav_BudgetPlanner", SymbolRegular.Savings24, typeof(AccountingViewModel), g2, acc, tab: 10);
        Item("Nav_VatReturn", SymbolRegular.ReceiptMoney24, typeof(AccountingViewModel), g2, acc, tab: 4);
        Item("Nav_PrintSettings", SymbolRegular.PrintAdd24, typeof(SettingsViewModel), g2, null, tab: 4, role: "admin");

        // ---- User Management ------------------------------------------------------------------
        const string g3 = NavGroups.Users;
        SystemMenu(g3, SymbolRegular.People24);
        Item("Nav_Users", SymbolRegular.People24, typeof(UsersViewModel), g3, null, role: "admin");
        Item("Nav_Roles", SymbolRegular.ShieldKeyhole24, typeof(RolesViewModel), g3, null, role: "admin");

        // ---- Products System ------------------------------------------------------------------
        const string g4 = NavGroups.Products;
        SystemMenu(g4, SymbolRegular.Cart24);
        Item("Nav_Warehouses", SymbolRegular.BuildingRetail24, typeof(InventorySetupViewModel), g4, invSetup, tab: 2);
        Item("Nav_StockTransfers", SymbolRegular.ArrowSwap24, typeof(StockViewModel), g4, stock, tab: 2);
        Item("Nav_WarehouseLoss", SymbolRegular.BoxDismiss24, typeof(StockViewModel), g4, stock, tab: 4);
        Item("Nav_MinStock", SymbolRegular.Warning24, typeof(StockViewModel), g4, stock, tab: 5);
        Item("Nav_Products", SymbolRegular.Box24, typeof(ProductsViewModel), g4, products, tab: -1);
        Item("Nav_ProductStock", SymbolRegular.BoxMultiple24, typeof(StockViewModel), g4, stock, tab: 0);
        Item("Nav_StockReceipts", SymbolRegular.BoxArrowLeft24, typeof(StockViewModel), g4, stock, tab: 1);
        Item("Nav_StoreCheck", SymbolRegular.ClipboardTaskListLtr24, typeof(StockViewModel), g4, stock, tab: 3);
        Header("Nav_InventorySetup", SymbolRegular.BuildingRetailMore24, g4);
        Item("Nav_Categories", Doc, typeof(InventorySetupViewModel), g4, invSetup, "Nav_InventorySetup", 0);
        Item("Nav_Units", Doc, typeof(InventorySetupViewModel), g4, invSetup, "Nav_InventorySetup", 1);
        Item("Nav_Zones", Doc, typeof(InventorySetupViewModel), g4, invSetup, "Nav_InventorySetup", 3);
        Item("Nav_WarehouseAccess", Doc, typeof(InventorySetupViewModel), g4, invSetup, "Nav_InventorySetup", 4);

        // ---- POS System -----------------------------------------------------------------------
        const string g5 = NavGroups.Pos;
        SystemMenu(g5, SymbolRegular.Layer24);
        Header("Nav_RetailPos", SymbolRegular.Cart24, g5);
        Item("Nav_Pos", SymbolRegular.Cart24, typeof(PosLauncherViewModel), g5, sell, "Nav_RetailPos", 0);
        Item("Nav_PosBalances", SymbolRegular.Wallet24, typeof(TreasuryViewModel), g5, trs, "Nav_RetailPos", 0);

        Header("Nav_RestaurantPos", SymbolRegular.FoodChickenLeg24, g5);
        Item("Nav_RestaurantPosOpen", SymbolRegular.Food24, typeof(PosLauncherViewModel), g5, sell, "Nav_RestaurantPos", 1);
        Item("Nav_Kitchen", SymbolRegular.FoodChickenLeg24, typeof(KitchenLauncherViewModel), g5,
            ErpPos.Sales.Contracts.RestaurantPermissions.ProductionScreen, "Nav_RestaurantPos");
        Item("Nav_PosAreasTables", SymbolRegular.Table24, typeof(PosSetupViewModel), g5, posSetup, "Nav_RestaurantPos", 2);
        Item("Nav_Layout", SymbolRegular.Grid24, typeof(PosSetupViewModel), g5, posSetup, "Nav_RestaurantPos", 3);
        Item("Nav_KitchenPrinters", SymbolRegular.Print24, typeof(SettingsViewModel), g5, null, "Nav_RestaurantPos", 4, "admin");
        Item("Nav_DaySummary", SymbolRegular.CalendarCheckmark24, typeof(PosShiftsViewModel), g5, shifts, "Nav_RestaurantPos", 1);
        Item("Nav_PosAudit", SymbolRegular.History24, typeof(InvoicesViewModel), g5, shifts, "Nav_RestaurantPos", 1);
        Item("Nav_MinStock", SymbolRegular.BoxDismiss24, typeof(StockViewModel), g5, stock, "Nav_RestaurantPos", 5);
        Item("Nav_RestaurantSettings", SymbolRegular.Options24, typeof(PosSetupViewModel), g5, posSetup, "Nav_RestaurantPos", 4);
        Item("Nav_RestaurantReports", SymbolRegular.DataBarVertical24, typeof(RestaurantReportsViewModel), g5, shifts, "Nav_RestaurantPos", 0);

        Header("Nav_KitchenProduction", SymbolRegular.FoodPizza24, g5);
        Item("Nav_Recipes", SymbolRegular.Book24, typeof(ProductsViewModel), g5, products, "Nav_KitchenProduction", 4);
        Item("Nav_ProductionOrders", SymbolRegular.TaskListLtr24, typeof(ProductionViewModel), g5, production, "Nav_KitchenProduction", 0);
        Item("Nav_KitchenStock", SymbolRegular.BoxMultiple24, typeof(StockViewModel), g5, stock, "Nav_KitchenProduction", 0);
        Item("Nav_ProductionPlans", SymbolRegular.CalendarLtr24, typeof(ProductionViewModel), g5, production, "Nav_KitchenProduction", 1);
        Item("Nav_Requisitions", SymbolRegular.ArrowSwap24, typeof(StockViewModel), g5, stock, "Nav_KitchenProduction", 2);
        Item("Nav_Buffets", SymbolRegular.FoodCake24, typeof(BuffetViewModel), g5, production, "Nav_KitchenProduction");
        Item("Nav_DailySpecials", SymbolRegular.Star24, typeof(DailySpecialsViewModel), g5, production, "Nav_KitchenProduction");
        Item("Nav_Losses", SymbolRegular.Delete24, typeof(StockViewModel), g5, stock, "Nav_KitchenProduction", 4);
        Item("Nav_CostControl", SymbolRegular.Calculator24, typeof(CostControlViewModel), g5, production, "Nav_KitchenProduction", 0);
        Item("Nav_CostAlerts", SymbolRegular.Warning24, typeof(CostControlViewModel), g5, production, "Nav_KitchenProduction", 1);
        Item("Nav_KitchenReports", SymbolRegular.DataBarVertical24, typeof(ProductionViewModel), g5, production, "Nav_KitchenProduction", 2);

        Item("Nav_PosShifts", SymbolRegular.Clock24, typeof(PosShiftsViewModel), g5, shifts, tab: 0);
        Item("Nav_EodReport", SymbolRegular.DocumentCheckmark24, typeof(PosShiftsViewModel), g5, shifts, tab: 1);
        Item("Nav_SalesTargets", SymbolRegular.Target24, typeof(SalesDocsViewModel), g5, salesDocs, tab: 3);
        Item("Nav_PrintBarcode", SymbolRegular.BarcodeScanner24, typeof(PrintBarcodeViewModel), g5, products);
        Item("Nav_PrintSettings", SymbolRegular.PrintAdd24, typeof(SettingsViewModel), g5, null, tab: 4, role: "admin");

        // ---- Expense Management ---------------------------------------------------------------
        const string g6 = NavGroups.Expenses;
        SystemMenu(g6, SymbolRegular.Payment24);
        Item("Nav_Expenses", SymbolRegular.Money24, typeof(PurchasesViewModel), g6, purchases, tab: 2);

        // ---- Settings -------------------------------------------------------------------------
        const string g7 = NavGroups.Settings;
        SystemMenu(g7, SymbolRegular.Settings24);
        Item("Nav_Settings", SymbolRegular.Settings24, typeof(SettingsViewModel), g7, null, tab: 0, role: "admin");
        Item("Nav_PosSetup", SymbolRegular.Options24, typeof(PosSetupViewModel), g7, posSetup, tab: 0);
        Item("Nav_Audit", SymbolRegular.History24, typeof(AuditViewModel), g7, "audit.view");
        Item("Nav_Backups", SymbolRegular.ArchiveArrowBack24, typeof(BackupsViewModel), g7, "backup.manage");
        Item("Nav_ServerDevices", SymbolRegular.Server24, typeof(ServerSettingsViewModel), g7, null, role: "admin");
    }
}
