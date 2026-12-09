using ErpPos.Inventory.Contracts;
using ErpPos.Treasury.Contracts;

namespace ErpPos.Sales.Contracts;

public static class SalesApi
{
    public const string PaymentMethods = "/api/v1/sales/payment-methods";
    public const string PriceLevels = "/api/v1/sales/price-levels";
    public const string Customers = "/api/v1/sales/customers";
    public const string Tills = "/api/v1/pos/tills";

    /// <summary>GET this PC's till (registered on first use).</summary>
    public const string MyTill = "/api/v1/pos/till";

    public const string Settings = "/api/v1/pos/settings";

    /// <summary>GET the till catalogue: POS categories and products with branch prices, variants and barcodes.</summary>
    public const string Catalog = "/api/v1/pos/catalog";

    public static string BranchPrices(Guid productId) => $"/api/v1/sales/products/{productId}/branch-prices";

    public static string CustomerBalance(Guid customerId) => $"/api/v1/sales/customers/{customerId}/balance";

    /// <summary>POST lines → prices as the till will charge them (branch price, price level, options).</summary>
    public const string Quote = "/api/v1/pos/quote";

    public const string Sales = "/api/v1/pos/sales";

    public static string Sale(Guid id) => $"/api/v1/pos/sales/{id}";

    public static string Void(Guid id) => $"/api/v1/pos/sales/{id}/void";

    /// <summary>GET the 80 mm receipt; copy=true marks a re-print.</summary>
    public static string Receipt(Guid id, bool copy) => $"/api/v1/pos/sales/{id}/receipt?copy={(copy ? "true" : "false")}";

    public const string Returns = "/api/v1/pos/returns";

    /// <summary>GET this till's shift state (open shift, suggested float, day closed).</summary>
    public const string Shift = "/api/v1/pos/shift";

    public const string ShiftOpen = "/api/v1/pos/shift/open";

    /// <summary>POST cash in / drop / expense on the open shift.</summary>
    public const string ShiftCash = "/api/v1/pos/shift/cash";

    public static string ShiftReport(Guid shiftId) => $"/api/v1/pos/shifts/{shiftId}/report";

    public static string ShiftClose(Guid shiftId) => $"/api/v1/pos/shifts/{shiftId}/close";

    /// <summary>GET the 80 mm X (open) or Z (closed) slip.</summary>
    public static string ShiftPrint(Guid shiftId) => $"/api/v1/pos/shifts/{shiftId}/print";

    /// <summary>GET ?date=&amp;branchId= — shifts of a day.</summary>
    public const string Shifts = "/api/v1/pos/shifts";

    /// <summary>GET ?date=&amp;branchId= the day summary; POST closes the day.</summary>
    public const string DayClose = "/api/v1/pos/day-close";

    public const string DayReopen = "/api/v1/pos/day-close/reopen";

    /// <summary>GET ?date=&amp;branchId= — 80 mm end-of-day slip.</summary>
    public const string DayPrint = "/api/v1/pos/day-close/print";
}

/// <summary>Permissions of the Sales module (POS actions themselves are the "pos.*" codes of LOGIN-POS-SECURITY §3.5).</summary>
public static class SalesPermissions
{
    public const string Sell = "pos.sell";
    public const string CustomersView = "customers.view";
    public const string CustomersManage = "customers.manage";
    public const string Setup = "sales.setup.manage";

    // Sensitive POS actions (Yes / With approval / No per role).
    public const string DiscountOverLimit = "pos.discount.over_limit";
    public const string PriceOverride = "pos.price.override";
    public const string CreditOverLimit = "pos.credit.over_limit";

    /// <summary>Take a credit (on account) payment at the POS: erp-saas "give pos credit".</summary>
    public const string CreditPayment = "pos.payment.credit";
    public const string NegativeStock = "pos.stock.negative";
    public const string Void = "pos.order.cancel";
    public const string Refund = "pos.refund";
    public const string CashMovement = "pos.cash.movement";
    public const string ShiftClose = "pos.shift.close";
    public const string DayClose = "pos.day.close";
}

// ---- setup ----------------------------------------------------------------------------------

/// <param name="Kind">0 cash, 1 card, 2 mobile money, 3 bank transfer, 4 credit (on account).</param>
/// <param name="AccountId">Treasury account the money goes to (cash: the till's drawer, whatever is set here).</param>
public sealed record PaymentMethodDto(Guid Id, string Code, string Name, int Kind, bool NeedsReference, int Sort, bool IsActive, Guid? AccountId = null);

public sealed record SavePaymentMethodRequest(string Code, string Name, int Kind, bool NeedsReference, int Sort, bool IsActive, Guid? AccountId = null);

/// <param name="Kind">0 percent off, 1 amount off each unit.</param>
public sealed record PriceLevelDto(Guid Id, string Name, int Kind, decimal Value, bool IsActive);

public sealed record SavePriceLevelRequest(string Name, int Kind, decimal Value, bool IsActive);

/// <param name="VariantId">Null = the product.</param>
public sealed record BranchPriceDto(Guid BranchId, Guid? VariantId, decimal Price);

public sealed record SaveBranchPricesRequest(IReadOnlyList<BranchPriceDto> Prices);

public sealed record TillDto(Guid Id, Guid DeviceId, Guid BranchId, string Code, string Name, Guid? WarehouseId, bool IsActive);

public sealed record SaveTillRequest(Guid BranchId, string Name, Guid? WarehouseId, bool IsActive);

/// <param name="MaxDiscountPercent">Discounts above this need "pos.discount.over_limit" (erp-saas default 10 %).</param>
public sealed record PosSettingsDto(decimal MaxDiscountPercent, Guid? WalkInCustomerId);

// ---- customers ------------------------------------------------------------------------------

public sealed record CustomerDto(Guid Id, string Code, string Name, string? TaxNumber, string? Phone, string? Email, string? Address,
    decimal CreditLimit, int CreditDays, Guid? PriceLevelId, bool IsWalkIn, bool IsActive, string? Note);

public sealed record SaveCustomerRequest(string? Code, string Name, string? TaxNumber, string? Phone, string? Email, string? Address,
    decimal CreditLimit, int CreditDays, Guid? PriceLevelId, bool IsActive, string? Note);

/// <param name="Overdue">Part of the outstanding amount past its due date.</param>
public sealed record CustomerBalanceDto(Guid CustomerId, decimal Outstanding, decimal Overdue, decimal CreditLimit, decimal Available);

// ---- POS documents --------------------------------------------------------------------------

/// <summary>A manager approval for one action (from the approvals API), sent when the server asked for it.</summary>
public sealed record ApprovalRef(string Action, Guid ApprovalId);

/// <param name="Qty">In the product's stock unit.</param>
/// <param name="UnitPrice">Only when the cashier changes the price (needs "pos.price.override").</param>
/// <param name="Discount">Discount amount on this line.</param>
/// <param name="WarehouseId">Picked warehouse for this line (PRODUCTS-INVENTORY §3.7); null = the sale's warehouse.</param>
public sealed record PosLineRequest(Guid ProductId, Guid? VariantId, decimal Qty, IReadOnlyList<ChosenOption>? Options = null,
    IReadOnlyList<Substitution>? Substitutions = null, decimal? UnitPrice = null, decimal Discount = 0, Guid? WarehouseId = null);

/// <param name="Amount">Amount handed over (cash may be more than due: the rest is change).</param>
public sealed record PosPaymentRequest(Guid PaymentMethodId, decimal Amount, string? Reference = null);

/// <param name="ClientOrderId">Made by the till; sending the same sale again returns the first result.</param>
/// <param name="DocumentType">0 cash sale, 1 credit sale, 2 internal consumption.</param>
/// <param name="SoldAtUtc">When it was sold (offline tills upload later); null = now.</param>
public sealed record CreatePosSaleRequest(Guid ClientOrderId, int DocumentType, Guid? CustomerId, Guid? WarehouseId, IReadOnlyList<PosLineRequest> Lines,
    decimal CartDiscount, decimal Tip, IReadOnlyList<PosPaymentRequest> Payments, string? Note = null, IReadOnlyList<ApprovalRef>? Approvals = null,
    DateTime? SoldAtUtc = null);

/// <param name="ApprovalAction">When ErrorCode is "approval.required": the action a manager must approve.</param>
public sealed record PosSaleResult(bool Success, string? ErrorCode, string? ErrorMessage, Guid? Id = null, string? Number = null,
    decimal Total = 0, decimal Change = 0, string? ApprovalAction = null)
{
    public static PosSaleResult Fail(string code, string message) => new(false, code, message);

    public static PosSaleResult NeedsApproval(string action, string message) => new(false, "approval.required", message, ApprovalAction: action);
}

/// <summary>A line priced as the till will charge it (before tax split).</summary>
public sealed record QuotedLine(Guid ProductId, Guid? VariantId, string Code, string Name, decimal UnitPrice, bool PriceIncludesTax, decimal TaxRatePercent, bool IsActive);

public sealed record QuoteRequest(Guid? CustomerId, Guid? WarehouseId, IReadOnlyList<PosLineRequest> Lines);

public sealed record PosSaleSummary(Guid Id, string Number, int DocumentType, int Status, DateTime SoldAtUtc, string? Customer, decimal Total,
    decimal Paid, string Till, string? User, Guid? OriginalSaleId);

public sealed record PosSaleLineDto(Guid Id, int LineNo, Guid ProductId, Guid? VariantId, string Code, string Description, decimal Qty, decimal UnitPrice,
    decimal Discount, decimal NetAmount, decimal TaxAmount, decimal Total, decimal ReturnedQty);

public sealed record PosPaymentDto(Guid PaymentMethodId, string Method, int Kind, decimal Amount, string? Reference);

public sealed record PosTaxDto(string Code, decimal RatePercent, decimal BaseAmount, decimal TaxAmount);

public sealed record PosSaleDto(PosSaleSummary Summary, decimal NetTotal, decimal TaxTotal, decimal CartDiscount, decimal Tip, decimal Change,
    DateOnly? CreditDueDate, string? Note, string? VoidReason, IReadOnlyList<PosSaleLineDto> Lines, IReadOnlyList<PosPaymentDto> Payments, IReadOnlyList<PosTaxDto> Taxes);

public sealed record VoidSaleRequest(string Reason);

public sealed record ReturnLineRequest(Guid OriginalLineId, decimal Qty);

/// <param name="Refunds">How the money goes back (cash sale); empty for a credit sale (the account is credited).</param>
public sealed record CreateReturnRequest(Guid ClientOrderId, Guid OriginalSaleId, IReadOnlyList<ReturnLineRequest> Lines, IReadOnlyList<PosPaymentRequest> Refunds, string Reason);

// ---- shifts and day close -------------------------------------------------------------------

public sealed record OpenShiftRequest(decimal OpeningFloat);

/// <param name="Kind">4 cash in, 5 cash drop, 6 expense (CashMoveKind).</param>
/// <param name="AccountId">Cash in: taken from this account; drop: put into it (safe, bank). Null = just the drawer.</param>
public sealed record CashMoveRequest(int Kind, decimal Amount, Guid? AccountId, string? Category, string? Note);

public sealed record CloseShiftRequest(decimal CountedCash, string? Note, string? CountDetail = null);

/// <summary>What the till shows before selling: its open shift, or what to open with.</summary>
public sealed record ShiftStateDto(CashSessionDto? Shift, string Till, Guid BranchId, decimal SuggestedFloat, bool DayClosed, string? OpenedBy);

public sealed record MethodTotal(Guid MethodId, string Method, int Kind, decimal Amount, int Count);

/// <summary>X report (shift open) / Z report (closed): sales by type and payment method, and the drawer.</summary>
public sealed record ShiftReportDto(CashSessionDto Shift, string Till, string? OpenedBy, string? ClosedBy, int SalesCount, decimal SalesTotal,
    decimal CreditSales, decimal InternalCost, int ReturnCount, decimal Returns, int VoidCount, decimal VoidTotal, decimal Discounts, decimal Tips,
    IReadOnlyList<MethodTotal> ByMethod, CashSummaryDto Cash);

public sealed record DayCloseRequest(Guid? BranchId, DateOnly? BusinessDate, string? Note);

public sealed record DaySummaryDto(Guid BranchId, string Branch, DateOnly BusinessDate, bool Closed, int SalesCount, decimal SalesTotal, decimal CreditSales,
    decimal Returns, decimal Expected, decimal Counted, decimal Difference, IReadOnlyList<MethodTotal> ByMethod, IReadOnlyList<ShiftReportDto> Shifts);

// ---- invoices and POS audit (Phase 2 part 6) ------------------------------------------------------

public static class InvoiceApi
{
    /// <summary>GET ?from=&amp;to=&amp;customerId=&amp;q=</summary>
    public const string Invoices = "/api/v1/sales/invoices";

    public static string Invoice(Guid id) => $"/api/v1/sales/invoices/{id}";

    public static string Print(Guid id) => $"/api/v1/sales/invoices/{id}/print";

    /// <summary>POST <see cref="IssueInvoiceRequest"/>: invoice for a POS document.</summary>
    public static string FromSale(Guid saleId) => $"/api/v1/pos/sales/{saleId}/invoice";

    /// <summary>GET ?from=&amp;to=&amp;tillId= — voids, returns and approvals at the POS.</summary>
    public const string PosAudit = "/api/v1/pos/audit";

    public static string PosAuditQuery(DateOnly from, DateOnly to) => $"{PosAudit}?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";
}

/// <param name="CustomerId">For a cash sale: who the invoice is for (not the walk-in customer). A credit sale uses its own customer.</param>
public sealed record IssueInvoiceRequest(Guid? CustomerId);

/// <param name="Kind">0 invoice (FT), 1 invoice-receipt (FR).</param>
/// <param name="Status">0 issued, 1 voided.</param>
public sealed record InvoiceDto(Guid Id, int Kind, string Number, int Status, Guid SaleId, string SaleNumber, Guid CustomerId, string CustomerName,
    string? CustomerTaxNumber, DateOnly Date, DateOnly? DueDate, decimal NetTotal, decimal TaxTotal, decimal Total);

public sealed record InvoiceResult(bool Success, string? ErrorCode, string? ErrorMessage, Guid? Id = null, string? Number = null)
{
    public static InvoiceResult Fail(string code, string message) => new(false, code, message);
}

/// <param name="Kind">void, return, discount, price, credit, negative_stock.</param>
public sealed record PosAuditRowDto(DateTime AtUtc, string Kind, Guid SaleId, string Number, Guid TillId, string Till, decimal Amount, string? Reason,
    Guid? UserId, string? User, Guid? ApprovedBy, string? Approver);
