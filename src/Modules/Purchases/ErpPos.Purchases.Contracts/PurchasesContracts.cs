namespace ErpPos.Purchases.Contracts;

public static class PurchasesApi
{
    public const string Vendors = "/api/v1/purchases/vendors";

    public static string VendorStatement(Guid vendorId) => $"/api/v1/purchases/vendors/{vendorId}/statement";

    /// <summary>GET ?type=&amp;status=&amp;vendorId=&amp;from=&amp;to=&amp;q= ; POST a draft.</summary>
    public const string Documents = "/api/v1/purchases/documents";

    public static string Document(Guid id) => $"/api/v1/purchases/documents/{id}";

    public static string Issue(Guid id) => $"/api/v1/purchases/documents/{id}/issue";

    /// <summary>POST <see cref="ConvertDocumentRequest"/>: a new draft from this document's open quantities.</summary>
    public static string Convert(Guid id) => $"/api/v1/purchases/documents/{id}/convert";

    public static string Void(Guid id) => $"/api/v1/purchases/documents/{id}/void";

    public static string Print(Guid id) => $"/api/v1/purchases/documents/{id}/print";

    /// <summary>GET ?vendorId= ; POST <see cref="CreateSupplierPaymentRequest"/>.</summary>
    public const string Payments = "/api/v1/purchases/payments";

    public static string VoidPayment(Guid id) => $"/api/v1/purchases/payments/{id}/void";
}

public static class PurchasesPermissions
{
    public const string View = "purchases.view";

    /// <summary>Vendors and purchase documents (draft, issue, convert, void).</summary>
    public const string Manage = "purchases.manage";

    /// <summary>Supplier payments.</summary>
    public const string Pay = "purchases.pay";
}

public sealed record VendorDto(Guid Id, string Code, string Name, string? TaxNumber, string? Phone, string? Email, string? Address, int PaymentDays, bool IsActive,
    string? Note, decimal Balance, decimal Overdue);

public sealed record SaveVendorRequest(string? Code, string Name, string? TaxNumber, string? Phone, string? Email, string? Address, int PaymentDays, bool IsActive,
    string? Note);

/// <param name="TaxCodeIds">Taxes on the line (a product's taxes when empty and a product is chosen).</param>
public sealed record PurchaseLineRequest(Guid? ProductId, Guid? VariantId, string? Description, decimal Qty, Guid? UnitId, decimal UnitCost, decimal Discount = 0,
    IReadOnlyList<Guid>? TaxCodeIds = null, string? LotNo = null, DateOnly? ExpiryDate = null, IReadOnlyList<string>? Serials = null, Guid? SourceLineId = null);

/// <param name="Type">0 quotation, 1 proforma, 2 order, 3 goods received, 4 bill, 5 bill credit note, 6 debit note.</param>
public sealed record SavePurchaseDocumentRequest(int Type, Guid VendorId, DateOnly Date, DateOnly? DueDate, Guid? WarehouseId, string? SupplierReference, string? Note,
    IReadOnlyList<PurchaseLineRequest> Lines, Guid? SourceDocumentId = null);

public sealed record ConvertDocumentRequest(int ToType);

public sealed record VoidPurchaseRequest(string Reason);

/// <param name="Status">0 draft, 1 open, 2 closed, 3 voided.</param>
public sealed record PurchaseDocSummaryDto(Guid Id, int Type, string Number, int Status, Guid VendorId, string Vendor, DateOnly Date, DateOnly? DueDate,
    string? SupplierReference, decimal Total, decimal Paid, decimal Outstanding, Guid? SourceDocumentId);

/// <param name="OpenQty">Not yet taken further (received for an order line, billed for a received line).</param>
public sealed record PurchaseLineDto(Guid Id, int LineNo, Guid? ProductId, Guid? VariantId, string Description, decimal Qty, Guid? UnitId, decimal UnitCost,
    decimal Discount, decimal NetAmount, decimal TaxAmount, decimal Total, bool IsStock, IReadOnlyList<Guid> TaxCodeIds, string? LotNo, DateOnly? ExpiryDate,
    IReadOnlyList<string> Serials, Guid? SourceLineId, decimal OpenQty);

public sealed record PurchaseDocDto(PurchaseDocSummaryDto Summary, Guid? WarehouseId, string? Note, decimal NetTotal, decimal TaxTotal, string? VoidReason,
    IReadOnlyList<PurchaseLineDto> Lines);

public sealed record AllocationRequest(Guid DocumentId, decimal Amount);

/// <param name="Allocations">Bills paid; empty = oldest open bills first.</param>
public sealed record CreateSupplierPaymentRequest(Guid VendorId, Guid MoneyAccountId, DateOnly? Date, decimal Amount, string? Reference, string? Note,
    IReadOnlyList<AllocationRequest>? Allocations = null);

public sealed record SupplierPaymentDto(Guid Id, string Number, Guid VendorId, string Vendor, DateOnly Date, Guid MoneyAccountId, decimal Amount, string? Reference,
    bool Voided, IReadOnlyList<AllocationRequest> Allocations);

public sealed record VendorStatementRowDto(DateOnly Date, string Number, string SourceType, decimal Debit, decimal Credit, decimal Balance, DateOnly? DueDate);

public sealed record VendorStatementDto(VendorDto Vendor, IReadOnlyList<VendorStatementRowDto> Rows);

public sealed record PurchaseResult(bool Success, string? ErrorCode, string? ErrorMessage, Guid? Id = null, string? Number = null)
{
    public static PurchaseResult Ok(Guid id, string? number = null) => new(true, null, null, id, number);

    public static PurchaseResult Fail(string code, string message) => new(false, code, message);
}

// ---- expenses (Phase 3 part 5) -----------------------------------------------------------------------

public static class ExpensesApi
{
    public const string Categories = "/api/v1/purchases/expense-categories";

    /// <summary>GET ?from=&amp;to=&amp;categoryId= ; POST <see cref="CreateExpenseRequest"/>.</summary>
    public const string Expenses = "/api/v1/purchases/expenses";

    public static string Void(Guid id) => $"/api/v1/purchases/expenses/{id}/void";

    public static string Print(Guid id) => $"/api/v1/purchases/expenses/{id}/print";
}

public sealed record ExpenseCategoryDto(Guid Id, string Name, bool IsActive);

public sealed record SaveExpenseCategoryRequest(string Name, bool IsActive);

/// <param name="PaidFromAccountId">Paid now from this treasury account; null = owed to <paramref name="VendorId"/>.</param>
public sealed record CreateExpenseRequest(DateOnly Date, Guid CategoryId, string Description, decimal NetAmount, Guid? TaxCodeId, Guid? VendorId, string? Reference,
    Guid? PaidFromAccountId);

/// <param name="Status">0 posted, 1 voided.</param>
public sealed record ExpenseDto(Guid Id, string Number, DateOnly Date, Guid CategoryId, string Category, string Description, Guid? VendorId, string? Vendor,
    string? Reference, decimal NetAmount, decimal TaxAmount, decimal Total, Guid? PaidFromAccountId, int Status);
