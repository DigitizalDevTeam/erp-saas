namespace ErpPos.Accounting.Contracts;

public static class AccountingApi
{
    public const string Accounts = "/api/v1/accounting/accounts";

    /// <summary>GET the mapping keys with their company account and overrides; PUT one row.</summary>
    public const string Mapping = "/api/v1/accounting/mapping";

    /// <summary>GET missing required keys and accounts that should be zero (POS clearing).</summary>
    public const string MappingCheck = "/api/v1/accounting/mapping/check";

    /// <summary>GET ?from=&amp;to=&amp;sourceType=&amp;accountId= ; POST a manual journal.</summary>
    public const string Journals = "/api/v1/accounting/journals";

    public static string Journal(Guid id) => $"/api/v1/accounting/journals/{id}";

    public static string Reverse(Guid id) => $"/api/v1/accounting/journals/{id}/reverse";

    /// <summary>GET ?from=&amp;to=&amp;branchId=</summary>
    public const string TrialBalance = "/api/v1/accounting/trial-balance";

    /// <summary>GET ?accountId=&amp;from=&amp;to=&amp;branchId= — account ledger with running balance.</summary>
    public const string Ledger = "/api/v1/accounting/ledger";

    public static string JournalsQuery(DateOnly from, DateOnly to, string? sourceType = null) =>
        $"{Journals}?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}" + (sourceType is null ? "" : $"&sourceType={Uri.EscapeDataString(sourceType)}");

    public static string TrialBalanceQuery(DateOnly from, DateOnly to, Guid? branchId) =>
        $"{TrialBalance}?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}" + (branchId is null ? "" : $"&branchId={branchId}");

    public static string LedgerQuery(Guid accountId, DateOnly from, DateOnly to, Guid? branchId) =>
        $"{Ledger}?accountId={accountId}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}" + (branchId is null ? "" : $"&branchId={branchId}");
}

public static class AccountingPermissions
{
    /// <summary>Chart, journals, trial balance, ledger.</summary>
    public const string View = "accounting.view";

    /// <summary>Edit the chart of accounts and the account mapping.</summary>
    public const string Manage = "accounting.manage";

    /// <summary>Post and reverse manual journals.</summary>
    public const string Journal = "accounting.journal";
}

/// <summary>What a mapping override can be scoped to.</summary>
public static class MappingScopes
{
    public const string Product = "product";
    public const string Category = "category";
    public const string Warehouse = "warehouse";
    public const string Branch = "branch";
    public const string PaymentMethod = "payment_method";
    public const string TaxCode = "tax_code";
    public const string MoneyAccount = "money_account";
    public const string ExpenseCategory = "expense_category";
}

/// <summary>A business role that needs an account (ACCOUNTING §3.3), with its seeded default.</summary>
/// <param name="Module">Group on the mapping screen.</param>
/// <param name="DefaultCode">Seeded PGC-NIRF account code.</param>
/// <param name="Scopes">Overrides allowed, most specific first.</param>
/// <param name="MustBeZero">A clearing account: its balance should come back to zero (shown on the check).</param>
public sealed record MappingKeyInfo(string Code, string Module, string DefaultCode, IReadOnlyList<string> Scopes, bool MustBeZero = false);

public static class MappingKeys
{
    public const string SalesRevenue = "sales.revenue";
    public const string SalesVatOutput = "sales.vat_output";
    public const string SalesReceivable = "sales.receivable";
    public const string PosClearing = "pos.sales_clearing";
    public const string PosTips = "pos.tips_payable";
    public const string PosPaymentClearing = "pos.payment_clearing";
    public const string PosCashOver = "pos.cash_over";
    public const string PosCashShort = "pos.cash_short";
    public const string TreasuryDrawer = "treasury.drawer";
    public const string TreasuryCash = "treasury.cash";
    public const string TreasuryBank = "treasury.bank";
    public const string TreasuryMobile = "treasury.mobile";
    public const string TreasuryInTransit = "treasury.in_transit";
    public const string TreasuryDrawerExpense = "treasury.drawer_expense";
    public const string TreasuryOtherReceipts = "treasury.other_receipts";
    public const string TreasuryOtherPayments = "treasury.other_payments";

    /// <summary>Advances to employees until they are settled (expenses justified or cash returned).</summary>
    public const string TreasuryStaffAdvance = "treasury.staff_advance";
    public const string TreasuryOpening = "treasury.opening";
    public const string InventoryAsset = "inventory.asset";
    public const string InventoryInTransit = "inventory.in_transit";
    public const string InventoryCogs = "inventory.cogs";
    public const string InventoryInternalUse = "inventory.internal_use";
    public const string InventoryLoss = "inventory.loss";
    public const string InventoryCountGain = "inventory.count_gain";
    public const string InventoryCountLoss = "inventory.count_loss";
    public const string InventoryOpening = "inventory.opening";
    public const string InventoryReceiptClearing = "inventory.receipt_clearing";
    public const string InventoryProduction = "inventory.production";
    public const string PurchasesPayable = "purchases.payable";
    public const string PurchasesExpense = "purchases.expense";
    public const string PurchasesVatInput = "purchases.vat_input";
    public const string PurchasesPriceVariance = "purchases.price_variance";
    public const string ExpensesExpense = "expenses.expense";
    public const string ClosingRetainedEarnings = "closing.retained_earnings";
    public const string VatSettlement = "vat.settlement";

    // Payroll (Phase 7): accrual on approval, payment of net pay and of IRPS / INSS to the state.
    public const string PayrollSalaries = "payroll.salaries";
    public const string PayrollSocialCharges = "payroll.social_charges";
    public const string PayrollNetPayable = "payroll.net_payable";
    public const string PayrollIrps = "payroll.irps";
    public const string PayrollInss = "payroll.inss";
    public const string PayrollLoans = "payroll.loans";
    public const string PayrollDeductions = "payroll.deductions";

    private static readonly string[] ProductScopes = [MappingScopes.Product, MappingScopes.Category, MappingScopes.Branch];
    private static readonly string[] StockScopes = [MappingScopes.Product, MappingScopes.Category, MappingScopes.Warehouse, MappingScopes.Branch];
    private static readonly string[] BranchOnly = [MappingScopes.Branch];

    public static readonly IReadOnlyList<MappingKeyInfo> All =
    [
        new(SalesRevenue, "sales", "711", ProductScopes),
        new(SalesVatOutput, "sales", "4433", [MappingScopes.TaxCode]),
        new(SalesReceivable, "sales", "411", BranchOnly),
        new(PosClearing, "pos", "459", BranchOnly, MustBeZero: true),
        new(PosTips, "pos", "451", BranchOnly),
        new(PosPaymentClearing, "pos", "133", [MappingScopes.PaymentMethod]),
        new(PosCashOver, "pos", "782", BranchOnly),
        new(PosCashShort, "pos", "682", BranchOnly),
        new(TreasuryDrawer, "treasury", "112", [MappingScopes.MoneyAccount, MappingScopes.Branch]),
        new(TreasuryCash, "treasury", "111", [MappingScopes.MoneyAccount, MappingScopes.Branch]),
        new(TreasuryBank, "treasury", "121", [MappingScopes.MoneyAccount]),
        new(TreasuryMobile, "treasury", "131", [MappingScopes.MoneyAccount]),
        new(TreasuryInTransit, "treasury", "132", BranchOnly),
        new(TreasuryDrawerExpense, "treasury", "621", BranchOnly),
        new(TreasuryOtherReceipts, "treasury", "788", BranchOnly),
        new(TreasuryOtherPayments, "treasury", "688", BranchOnly),
        new(TreasuryStaffAdvance, "treasury", "452", BranchOnly, MustBeZero: false),
        new(TreasuryOpening, "treasury", "591", []),
        new(PayrollSalaries, "payroll", "631", BranchOnly),
        new(PayrollSocialCharges, "payroll", "635", BranchOnly),
        new(PayrollNetPayable, "payroll", "453", [], MustBeZero: false),
        new(PayrollIrps, "payroll", "4441", [], MustBeZero: false),
        new(PayrollInss, "payroll", "4451", [], MustBeZero: false),
        new(PayrollLoans, "payroll", "452", [], MustBeZero: false),
        new(PayrollDeductions, "payroll", "454", [], MustBeZero: false),
        new(InventoryAsset, "inventory", "261", StockScopes),
        new(InventoryInTransit, "inventory", "262", BranchOnly, MustBeZero: false),
        new(InventoryCogs, "inventory", "611", StockScopes),
        new(InventoryInternalUse, "inventory", "622", StockScopes),
        new(InventoryLoss, "inventory", "681", StockScopes),
        new(InventoryCountGain, "inventory", "781", StockScopes),
        new(InventoryCountLoss, "inventory", "683", StockScopes),
        new(InventoryOpening, "inventory", "591", []),
        new(InventoryReceiptClearing, "inventory", "428", BranchOnly),
        new(InventoryProduction, "inventory", "611", StockScopes),
        new(PurchasesPayable, "purchases", "421", BranchOnly),
        new(PurchasesExpense, "purchases", "623", ProductScopes),
        new(PurchasesVatInput, "purchases", "4432", [MappingScopes.TaxCode]),
        new(PurchasesPriceVariance, "purchases", "611", StockScopes),
        new(ExpensesExpense, "expenses", "623", [MappingScopes.ExpenseCategory, MappingScopes.Branch]),
        new(ClosingRetainedEarnings, "closing", "592", []),
        new(VatSettlement, "closing", "4435", []),
    ];

    public static MappingKeyInfo? Find(string code) => All.FirstOrDefault(k => k.Code == code);
}

/// <param name="Class">0 asset, 1 liability, 2 equity, 3 income, 4 expense.</param>
public sealed record LedgerAccountDto(Guid Id, string Code, string Name, int Class, Guid? ParentId, int Level, bool IsPostable, bool AllowManual,
    bool IsControl, bool IsActive);

public sealed record SaveLedgerAccountRequest(string Code, string Name, int Class, Guid? ParentId, bool AllowManual, bool IsControl, bool IsActive);

public sealed record MappingRowDto(Guid? Id, string Key, string? ScopeType, Guid? ScopeId, string? ScopeName, Guid AccountId, string AccountCode, string AccountName);

public sealed record MappingKeyDto(string Key, string Module, IReadOnlyList<string> Scopes, bool MustBeZero, MappingRowDto? Default,
    IReadOnlyList<MappingRowDto> Overrides);

/// <summary>Set (AccountId given) or remove (AccountId null, only for overrides) one mapping row.</summary>
public sealed record SaveMappingRequest(string Key, string? ScopeType, Guid? ScopeId, Guid? AccountId);

public sealed record MappingCheckDto(IReadOnlyList<string> MissingKeys, IReadOnlyList<ClearingBalanceDto> Clearing, bool Ok);

public sealed record ClearingBalanceDto(string Key, string AccountCode, string AccountName, decimal Balance);

/// <param name="Kind">0 general, 1 POS, 2 stock, 3 treasury, 4 opening.</param>
/// <param name="Status">0 posted, 1 reversed.</param>
public sealed record JournalSummaryDto(Guid Id, string Number, int Kind, DateOnly Date, Guid? BranchId, string Description, string SourceType, Guid SourceId,
    string? Reference, int Status, decimal Total, DateTime PostedAtUtc);

public sealed record JournalLineDto(int LineNo, Guid AccountId, string AccountCode, string AccountName, decimal Debit, decimal Credit, Guid? BranchId,
    int? PartyType, Guid? PartyId, Guid? TaxCodeId, decimal? TaxBase, string? Description);

public sealed record JournalDto(JournalSummaryDto Summary, Guid? ReversalOfId, Guid? ReversedById, IReadOnlyList<JournalLineDto> Lines);

public sealed record ManualJournalLine(Guid AccountId, decimal Debit, decimal Credit, string? Description, Guid? BranchId, Guid? CostCentreId = null);

public sealed record CreateJournalRequest(DateOnly Date, string Description, string? Reference, Guid? BranchId, IReadOnlyList<ManualJournalLine> Lines,
    bool Opening = false);

public sealed record ReverseJournalRequest(DateOnly? Date, string Reason);

// ---- fixed assets (erp-saas Fixed Assets) -----------------------------------------------------

public static class AssetPermissions
{
    public const string View = "assets.view";

    /// <summary>Register, acquire, depreciate, transfer and dispose assets; categories and locations.</summary>
    public const string Manage = "assets.manage";
}

public static class AssetApi
{
    /// <summary>GET ; POST <see cref="SaveAssetCategoryRequest"/>.</summary>
    public const string Categories = "/api/v1/assets/categories";

    public static string Category(Guid id) => $"/api/v1/assets/categories/{id}";

    /// <summary>GET ; POST <see cref="SaveAssetLocationRequest"/>.</summary>
    public const string Locations = "/api/v1/assets/locations";

    public static string Location(Guid id) => $"/api/v1/assets/locations/{id}";

    /// <summary>GET ?status=&amp;categoryId=&amp;q= ; POST <see cref="SaveAssetRequest"/> (a draft).</summary>
    public const string Assets = "/api/v1/assets";

    /// <summary>GET one (with its schedule and history) ; PUT <see cref="SaveAssetRequest"/> (a draft only).</summary>
    public static string Asset(Guid id) => $"/api/v1/assets/{id}";

    /// <summary>POST <see cref="AcquireAssetRequest"/>: capitalize (posts the cost).</summary>
    public static string Acquire(Guid id) => $"/api/v1/assets/{id}/acquire";

    /// <summary>POST <see cref="AssetEventRequest"/>: transfer / assign, maintenance, verification.</summary>
    public static string Events(Guid id) => $"/api/v1/assets/{id}/events";

    /// <summary>POST <see cref="DisposeAssetRequest"/>.</summary>
    public static string Dispose(Guid id) => $"/api/v1/assets/{id}/dispose";

    /// <summary>GET ?id= : the asset tag (label with number and QR-like code text).</summary>
    public static string Tag(Guid id) => $"/api/v1/assets/{id}/tag";

    /// <summary>GET: the depreciation schedule of one asset (A4 #68).</summary>
    public static string SchedulePrint(Guid id) => $"/api/v1/assets/{id}/schedule";

    /// <summary>POST <see cref="ImportAssetsRequest"/>: existing assets with their depreciation to date.</summary>
    public const string Import = "/api/v1/assets/import";

    /// <summary>GET the runs ; POST <see cref="DepreciationRunRequest"/> (one month).</summary>
    public const string Runs = "/api/v1/assets/depreciation";

    /// <summary>GET ?asOf= : the asset register (A4 #67) as a rendered document.</summary>
    public const string Register = "/api/v1/assets/register";
}

public sealed record SaveAssetCategoryRequest(string Code, string Name, Guid AssetAccountId, Guid AccumulatedAccountId, Guid DepreciationAccountId, int LifeMonths,
    decimal ResidualPct, bool IsActive);

public sealed record AssetCategoryDto(Guid Id, string Code, string Name, Guid AssetAccountId, string AssetAccount, Guid AccumulatedAccountId, string AccumulatedAccount,
    Guid DepreciationAccountId, string DepreciationAccount, int LifeMonths, decimal ResidualPct, bool IsActive, int Assets);

public sealed record SaveAssetLocationRequest(string Name, Guid? BranchId, bool IsActive);

public sealed record AssetLocationDto(Guid Id, string Name, Guid? BranchId, bool IsActive);

/// <param name="LifeMonths">0 = the category's.</param>
/// <param name="ResidualValue">null = the category's residual % of the cost.</param>
public sealed record SaveAssetRequest(string Name, Guid CategoryId, string? SerialNo, Guid? LocationId, Guid? EmployeeId, Guid? BranchId, DateOnly AcquiredOn,
    decimal Cost, decimal? ResidualValue, int LifeMonths, string? Note);

/// <param name="CreditAccountId">What pays for it: the supplier of fixed assets (default), a bank or cash account.</param>
public sealed record AcquireAssetRequest(Guid? CreditAccountId);

/// <param name="Kind">0 transfer / assign, 1 maintenance, 2 verification.</param>
public sealed record AssetEventRequest(int Kind, DateOnly Date, Guid? LocationId, Guid? EmployeeId, decimal Cost, string? Note);

/// <param name="Amount">Received for it (0 = written off).</param>
/// <param name="ReceiveAccountId">Where the money went (bank / cash); required when Amount &gt; 0.</param>
public sealed record DisposeAssetRequest(DateOnly Date, decimal Amount, Guid? ReceiveAccountId, string? Note);

/// <param name="Period">Any day of the month to depreciate.</param>
public sealed record DepreciationRunRequest(DateOnly Period);

/// <summary>One existing asset to bring in (erp-saas Import Assets).</summary>
/// <param name="Accumulated">Depreciation already done before the import date.</param>
/// <param name="MonthsLeft">Months of life still to depreciate from the month after the import date.</param>
public sealed record ImportAssetRow(string Name, string CategoryCode, string? SerialNo, string? Location, DateOnly AcquiredOn, decimal Cost, decimal Residual, decimal Accumulated,
    int MonthsLeft);

/// <param name="AsOf">Import date: the opening balance is posted on it, depreciation goes on from the next month.</param>
public sealed record ImportAssetsRequest(DateOnly AsOf, IReadOnlyList<ImportAssetRow> Rows);

public sealed record ImportAssetsResultDto(int Imported, IReadOnlyList<string> Errors);

/// <param name="Status">0 draft, 1 active, 2 disposed.</param>
public sealed record AssetDto(Guid Id, string Number, string Name, Guid CategoryId, string Category, string? SerialNo, Guid? LocationId, string? Location, Guid? EmployeeId,
    Guid? BranchId, DateOnly AcquiredOn, decimal Cost, decimal ResidualValue, int LifeMonths, decimal Monthly, decimal Accumulated, decimal BookValue, int Status,
    DateOnly? DisposedOn, decimal DisposalAmount, string? Note);

public sealed record AssetScheduleRowDto(DateOnly Period, decimal Amount, decimal Accumulated, decimal BookValue, bool Posted);

/// <param name="Kind">0 transfer, 1 maintenance, 2 verification.</param>
public sealed record AssetEventDto(Guid Id, DateOnly Date, int Kind, string? Location, Guid? EmployeeId, decimal Cost, string? Note);

public sealed record AssetDetailDto(AssetDto Asset, IReadOnlyList<AssetScheduleRowDto> Schedule, IReadOnlyList<AssetEventDto> Events);

public sealed record DepreciationRunDto(Guid Id, DateOnly Period, int AssetCount, decimal Total, string? JournalNumber);

// ---- cost centres (erp-saas Cost Centres) ------------------------------------------------------

public static class CostCentrePermissions
{
    /// <summary>Approve or reject cost-centre budgets (not one's own submission).</summary>
    public const string ApproveBudget = "budgets.approve";
}

public static class CostCentreApi
{
    /// <summary>GET ; POST <see cref="SaveCostCentreRequest"/>.</summary>
    public const string Centres = "/api/v1/costcentres";

    public static string Centre(Guid id) => $"/api/v1/costcentres/{id}";

    /// <summary>GET ?year= : the budget of a cost centre (lines with actuals) ; PUT <see cref="SaveCostBudgetRequest"/>.</summary>
    public static string Budget(Guid id) => $"/api/v1/costcentres/{id}/budget";

    public static string SubmitBudget(Guid id) => $"/api/v1/costcentres/{id}/budget/submit";

    /// <summary>POST <see cref="CostBudgetDecisionRequest"/>.</summary>
    public static string DecideBudget(Guid id) => $"/api/v1/costcentres/{id}/budget/decide";

    /// <summary>GET ; POST <see cref="SaveAllocationTemplateRequest"/>.</summary>
    public const string Templates = "/api/v1/costcentres/allocations";

    public static string Template(Guid id) => $"/api/v1/costcentres/allocations/{id}";

    /// <summary>POST <see cref="RunAllocationRequest"/>.</summary>
    public static string RunTemplate(Guid id) => $"/api/v1/costcentres/allocations/{id}/run";

    /// <summary>GET ?from=&amp;to= : income, expense, result, budget and variance per cost centre.</summary>
    public const string Report = "/api/v1/costcentres/report";
}

public sealed record SaveCostCentreRequest(string Code, string Name, Guid? ParentId, Guid? BranchId, Guid? ManagerUserId, bool IsActive);

public sealed record CostCentreDto(Guid Id, string Code, string Name, Guid? ParentId, Guid? BranchId, Guid? ManagerUserId, bool IsActive);

public sealed record CostBudgetLineInput(Guid AccountId, IReadOnlyList<decimal> Months);

public sealed record SaveCostBudgetRequest(int Year, IReadOnlyList<CostBudgetLineInput> Lines);

public sealed record CostBudgetDecisionRequest(int Year, bool Approve, string? Note);

/// <param name="Actual">Posted on the account with this cost centre, per month (expense: debit − credit; income: credit − debit).</param>
public sealed record CostBudgetLineDto(Guid AccountId, string Account, IReadOnlyList<decimal> Months, IReadOnlyList<decimal> Actual, decimal Total, decimal ActualTotal);

/// <param name="Status">0 draft, 1 submitted, 2 approved, 3 rejected.</param>
public sealed record CostBudgetDto(Guid CostCentreId, int Year, int Status, string? Note, IReadOnlyList<CostBudgetLineDto> Lines);

public sealed record AllocationTargetInput(Guid CostCentreId, decimal Percent);

public sealed record SaveAllocationTemplateRequest(string Name, Guid AccountId, Guid? SourceCostCentreId, bool IsActive, IReadOnlyList<AllocationTargetInput> Targets);

public sealed record AllocationTemplateDto(Guid Id, string Name, Guid AccountId, string Account, Guid? SourceCostCentreId, bool IsActive,
    IReadOnlyList<AllocationTargetInput> Targets, IReadOnlyList<DateOnly> PeriodsRun);

/// <param name="Period">Any day of the month.</param>
public sealed record RunAllocationRequest(DateOnly Period);

/// <param name="CostCentreId">Null row = lines without a cost centre.</param>
public sealed record CostCentreReportRowDto(Guid? CostCentreId, string Code, string Name, decimal Income, decimal Expense, decimal Result, decimal Budget, decimal Variance);

// ---- cash-flow forecast (erp-saas Treasury → Cash Flow) ---------------------------------------

public static class CashForecastApi
{
    /// <summary>GET ?weeks= : money now, then week by week what comes in and goes out.</summary>
    public const string Forecast = "/api/v1/treasury/forecast";
}

/// <param name="Alert">The week ends below zero.</param>
public sealed record CashForecastWeekDto(DateOnly WeekStart, decimal Opening, decimal In, decimal Out, decimal Closing, bool Alert, IReadOnlyList<CashForecastItemDto> Items);

/// <param name="Kind">0 customer invoice, 1 billing contract, 2 supplier bill, 3 payment request.</param>
public sealed record CashForecastItemDto(DateOnly Date, int Kind, string Reference, string Party, decimal Amount);

public sealed record CashForecastDto(decimal MoneyNow, IReadOnlyList<CashForecastWeekDto> Weeks);

public sealed record AccountingResult(bool Success, string? ErrorCode, string? ErrorMessage, Guid? Id = null, string? Number = null)
{
    public static AccountingResult Ok(Guid id, string? number = null) => new(true, null, null, id, number);

    public static AccountingResult Fail(string code, string message) => new(false, code, message);
}

public sealed record TrialBalanceRowDto(Guid AccountId, string Code, string Name, int Class, decimal OpeningDebit, decimal OpeningCredit,
    decimal Debit, decimal Credit, decimal ClosingDebit, decimal ClosingCredit);

public sealed record TrialBalanceDto(DateOnly From, DateOnly To, Guid? BranchId, IReadOnlyList<TrialBalanceRowDto> Rows, decimal TotalDebit,
    decimal TotalCredit, bool Balanced);

public sealed record LedgerRowDto(Guid JournalId, string Number, DateOnly Date, string Description, string? Reference, decimal Debit, decimal Credit,
    decimal Balance);

public sealed record AccountLedgerDto(LedgerAccountDto Account, DateOnly From, DateOnly To, decimal Opening, decimal Debit, decimal Credit, decimal Closing,
    IReadOnlyList<LedgerRowDto> Rows);

// ---- VAT (Phase 2 part 6): Modelo A and tax summary from the ledger's tax lines -------------------

public static class VatApi
{
    /// <summary>POST <see cref="VatReturnRequest"/> → <see cref="VatReturnDto"/>.</summary>
    public const string ModeloA = "/api/v1/accounting/vat/modelo-a";

    /// <summary>POST <see cref="VatReturnRequest"/> → rendered A4 (#58).</summary>
    public const string ModeloAPrint = "/api/v1/accounting/vat/modelo-a/print";

    /// <summary>GET ?from=&amp;to= → <see cref="TaxSummaryDto"/>.</summary>
    public const string TaxSummary = "/api/v1/accounting/vat/tax-summary";

    /// <summary>GET ?from=&amp;to= → rendered A4 (#49).</summary>
    public const string TaxSummaryPrint = "/api/v1/accounting/vat/tax-summary/print";

    public static string TaxSummaryQuery(DateOnly from, DateOnly to, bool print = false) =>
        $"{(print ? TaxSummaryPrint : TaxSummary)}?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";
}

/// <summary>
/// The month to declare and the boxes the ledger can't know yet (purchases come in Phase 3).
/// A null box is calculated (03 = exempt sales from the 0 % tax lines) or zero.
/// </summary>
public sealed record VatReturnRequest(int Year, int Month, bool InsideDeadline, decimal? F03 = null, decimal? F04 = null, decimal? F05 = null,
    decimal? F06 = null, decimal? F07 = null, decimal? F08 = null, decimal? F09 = null, decimal? F10 = null, decimal? F16 = null, decimal? F19 = null);

/// <param name="Fields">Boxes "01" … "21".</param>
public sealed record VatReturnDto(int Year, int Month, bool InsideDeadline, DateOnly From, DateOnly To, IReadOnlyDictionary<string, decimal> Fields,
    IReadOnlyList<TaxSummaryRowDto> Output);

public sealed record TaxSummaryRowDto(Guid TaxCodeId, string Code, string Name, decimal RatePercent, decimal Base, decimal Tax, int Lines);

public sealed record TaxSummaryDto(DateOnly From, DateOnly To, IReadOnlyList<TaxSummaryRowDto> Rows, decimal TotalBase, decimal TotalTax);

public static class VatBoxes
{
    /// <summary>Boxes typed by the user (the rest are calculated).</summary>
    public static readonly IReadOnlyList<string> Manual = ["03", "04", "05", "06", "07", "08", "09", "10", "16", "19"];

    public static readonly IReadOnlyList<string> All = ["01", "02", "03", "04", "05", "06", "07", "08", "09", "10", "11", "12", "13", "14", "15", "16", "17", "18", "19", "20", "21"];
}

// ---- fiscal years, periods, closing (Phase 4 part 1) -------------------------------------------------

public static class FiscalApi
{
    /// <summary>GET the years with their periods; POST <see cref="CreateFiscalYearRequest"/>.</summary>
    public const string Years = "/api/v1/accounting/fiscal-years";

    public static string Period(Guid periodId) => $"/api/v1/accounting/periods/{periodId}";

    public static string Close(Guid yearId) => $"/api/v1/accounting/fiscal-years/{yearId}/close";

    public static string Reopen(Guid yearId) => $"/api/v1/accounting/fiscal-years/{yearId}/reopen";
}

/// <param name="Status">0 open, 1 soft locked, 2 closed.</param>
public sealed record FiscalPeriodDto(Guid Id, int Number, DateOnly StartDate, DateOnly EndDate, int Status);

/// <param name="Status">0 open, 1 closed.</param>
public sealed record FiscalYearDto(Guid Id, string Name, DateOnly StartDate, DateOnly EndDate, int Status, Guid? ClosingJournalId, string? ClosingJournalNumber,
    IReadOnlyList<FiscalPeriodDto> Periods);

/// <param name="StartDate">First day; the year has 12 monthly periods from it.</param>
public sealed record CreateFiscalYearRequest(DateOnly StartDate, string? Name = null);

public sealed record SetPeriodStatusRequest(int Status);

public static class FiscalPermissions
{
    /// <summary>Create years, lock / close periods, close and reopen a year.</summary>
    public const string Close = "accounting.close";

    /// <summary>Post into a soft-locked period (corrections).</summary>
    public const string PeriodOverride = "accounting.period_override";
}

// ---- financial statements (Phase 4 part 2) ----------------------------------------------------------

public static class ReportsApi
{
    /// <summary>GET ?kind=&amp;from=&amp;to=&amp;branchId=&amp;compare= → <see cref="ReportDto"/>; kind = balance_sheet | pnl | cash_flow | ageing_ar | ageing_ap | trial_balance.</summary>
    public const string Report = "/api/v1/accounting/reports";

    /// <summary>Same query → rendered A4.</summary>
    public const string Print = "/api/v1/accounting/reports/print";

    public static string JournalVoucher(Guid journalId) => $"/api/v1/accounting/journals/{journalId}/print";

    public static string Query(string kind, DateOnly from, DateOnly to, Guid? branchId, bool compare, bool print = false) =>
        $"{(print ? Print : Report)}?kind={kind}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&compare={(compare ? "true" : "false")}" + (branchId is null ? "" : $"&branchId={branchId}");

    public static readonly IReadOnlyList<string> Kinds = ["balance_sheet", "pnl", "cash_flow", "ageing_ar", "ageing_ap", "trial_balance"];
}

/// <param name="Level">0 section, 1 group, 2 account / detail.</param>
public sealed record ReportRowDto(string Label, IReadOnlyList<decimal?> Values, int Level, bool IsTotal, string? Code = null);

public sealed record ReportDto(string Kind, string Title, string Subtitle, IReadOnlyList<string> Columns, IReadOnlyList<ReportRowDto> Rows);

// ---- VAT settlement and bank reconciliation (Phase 4 part 3) -------------------------------------------

public static class SettlementApi
{
    /// <summary>POST <see cref="VatSettlementRequest"/>.</summary>
    public const string VatSettlement = "/api/v1/accounting/vat/settle";
}

public sealed record VatSettlementRequest(int Year, int Month);

public static class ReconciliationApi
{
    /// <summary>GET ?accountId= ; POST <see cref="ImportStatementRequest"/>.</summary>
    public const string Statements = "/api/v1/accounting/bank-statements";

    public static string Statement(Guid id) => $"/api/v1/accounting/bank-statements/{id}";

    public static string AutoMatch(Guid id) => $"/api/v1/accounting/bank-statements/{id}/auto-match";

    public static string Match(Guid lineId) => $"/api/v1/accounting/bank-statement-lines/{lineId}/match";
}

/// <param name="Csv">The statement file's text.</param>
/// <param name="Preset">0 = date;description;amount, 1 = date;description;debit;credit, 2 = date;reference;description;amount.</param>
/// <param name="DateFormat">e.g. dd/MM/yyyy (default) or yyyy-MM-dd.</param>
public sealed record ImportStatementRequest(Guid AccountId, string Csv, int Preset, string? DateFormat, decimal ClosingBalance, string? FileName, bool HasHeader = true);

public sealed record BankStatementDto(Guid Id, Guid AccountId, string Account, DateOnly FromDate, DateOnly ToDate, decimal ClosingBalance, int Lines, int Matched,
    string? FileName);

public sealed record StatementLineDto(Guid Id, DateOnly Date, string Description, string? Reference, decimal Amount, Guid? MatchedJournalLineId, string? MatchedText);

/// <summary>A ledger line of the bank account not yet matched to any statement line.</summary>
public sealed record OpenLedgerLineDto(Guid JournalLineId, DateOnly Date, string Number, string Description, decimal Amount);

/// <param name="LedgerBalance">The bank account's balance in the books at the statement end.</param>
/// <param name="Difference">Statement closing balance − ledger balance; explained by the unmatched items.</param>
public sealed record ReconciliationDto(BankStatementDto Statement, decimal LedgerBalance, decimal Difference, IReadOnlyList<StatementLineDto> Lines,
    IReadOnlyList<OpenLedgerLineDto> OpenLedger);

/// <param name="JournalLineId">Null to unmatch.</param>
public sealed record MatchLineRequest(Guid? JournalLineId);

// ---- recurring journals, journal import, budgets (Phase 4 part 3b) ------------------------------------

public static class RecurringApi
{
    /// <summary>GET the templates; POST <see cref="SaveRecurringJournalRequest"/>.</summary>
    public const string Templates = "/api/v1/accounting/recurring";

    public static string Template(Guid id) => $"/api/v1/accounting/recurring/{id}";

    /// <summary>POST: posts every journal that is due (up to today).</summary>
    public const string RunDue = "/api/v1/accounting/recurring/run";

    /// <summary>POST <see cref="ImportJournalsRequest"/> → <see cref="JournalImportReport"/>.</summary>
    public const string Import = "/api/v1/accounting/journals/import";

    /// <summary>GET ?year=&amp;branchId= → budget lines; PUT <see cref="SaveBudgetRequest"/>.</summary>
    public const string Budgets = "/api/v1/accounting/budgets";
}

/// <param name="Frequency">0 monthly, 1 quarterly, 2 yearly.</param>
public sealed record SaveRecurringJournalRequest(string Description, string? Reference, int Frequency, DateOnly NextDate, DateOnly? EndDate, Guid? BranchId, bool IsActive,
    IReadOnlyList<ManualJournalLine> Lines);

public sealed record RecurringJournalDto(Guid Id, string Description, string? Reference, int Frequency, DateOnly NextDate, DateOnly? EndDate, bool IsActive, decimal Total,
    IReadOnlyList<ManualJournalLine> Lines);

/// <param name="Csv">Columns: date; reference; description; account code; debit; credit — rows with the same reference make one journal.</param>
public sealed record ImportJournalsRequest(string Csv, string? DateFormat, bool HasHeader = true);

/// <param name="Duplicates">References already imported before (skipped).</param>
/// <param name="Errors">Journals refused, with the reason.</param>
public sealed record JournalImportReport(int Rows, int Created, IReadOnlyList<string> Duplicates, IReadOnlyList<string> Errors, IReadOnlyList<string> Numbers);

public sealed record BudgetLineDto(Guid AccountId, string AccountCode, string AccountName, int Month, decimal Amount, decimal Actual);

public sealed record SaveBudgetRequest(Guid AccountId, Guid? BranchId, int Year, IReadOnlyList<decimal> Months);
