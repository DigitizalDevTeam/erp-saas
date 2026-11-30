namespace ErpPos.Sales.Contracts;

public static class SalesDocApi
{
    /// <summary>GET ?type=&amp;status=&amp;customerId=&amp;from=&amp;to=&amp;q= ; POST a draft.</summary>
    public const string Documents = "/api/v1/sales/documents";

    public static string Document(Guid id) => $"/api/v1/sales/documents/{id}";

    public static string Issue(Guid id) => $"/api/v1/sales/documents/{id}/issue";

    public static string Convert(Guid id) => $"/api/v1/sales/documents/{id}/convert";

    public static string Void(Guid id) => $"/api/v1/sales/documents/{id}/void";

    public static string Print(Guid id) => $"/api/v1/sales/documents/{id}/print";

    /// <summary>GET ?customerId= ; POST <see cref="CreateCustomerReceiptRequest"/>.</summary>
    public const string Receipts = "/api/v1/sales/receipts";

    public static string VoidReceipt(Guid id) => $"/api/v1/sales/receipts/{id}/void";

    public static string CustomerStatement(Guid customerId) => $"/api/v1/sales/customers/{customerId}/statement";

    public static string StatementPrint(Guid customerId) => $"/api/v1/sales/customers/{customerId}/statement/print";
}

public static class SalesDocPermissions
{
    public const string View = "sales.view";

    /// <summary>Sales documents (draft, issue, convert, void).</summary>
    public const string Manage = "sales.manage";

    /// <summary>Customer receipts.</summary>
    public const string Receive = "sales.receive";
}

/// <param name="UnitPrice">Price per unit; with or without VAT per <paramref name="PriceIncludesTax"/> (a product's own when null).</param>
public sealed record SalesLineRequest(Guid? ProductId, Guid? VariantId, string? Description, decimal Qty, Guid? UnitId, decimal? UnitPrice, bool? PriceIncludesTax = null,
    decimal Discount = 0, IReadOnlyList<Guid>? TaxCodeIds = null, Guid? SourceLineId = null);

/// <param name="Type">0 quotation, 1 proforma, 2 proposal, 3 invoice, 4 delivery note, 5 credit note.</param>
/// <param name="MovesStock">Invoice: the goods go now. Credit note: the goods come back.</param>
public sealed record SaveSalesDocumentRequest(int Type, Guid CustomerId, DateOnly Date, DateOnly? DueDate, Guid? WarehouseId, string? CustomerReference, string? Note,
    bool MovesStock, IReadOnlyList<SalesLineRequest> Lines, Guid? SourceDocumentId = null);

public sealed record ConvertSalesRequest(int ToType);

public sealed record VoidSalesRequest(string Reason);

/// <param name="Status">0 draft, 1 open, 2 closed, 3 voided.</param>
public sealed record SalesDocSummaryDto(Guid Id, int Type, string Number, int Status, Guid CustomerId, string Customer, DateOnly Date, DateOnly? DueDate,
    string? CustomerReference, decimal Total, decimal Paid, decimal Outstanding, Guid? SourceDocumentId);

public sealed record SalesLineDto(Guid Id, int LineNo, Guid? ProductId, Guid? VariantId, string Description, decimal Qty, Guid? UnitId, decimal UnitPrice,
    bool PriceIncludesTax, decimal Discount, decimal NetAmount, decimal TaxAmount, decimal Total, bool IsStock, IReadOnlyList<Guid> TaxCodeIds, Guid? SourceLineId,
    decimal OpenQty);

public sealed record SalesDocDto(SalesDocSummaryDto Summary, Guid? WarehouseId, bool MovesStock, string? Note, decimal NetTotal, decimal TaxTotal, string? VoidReason,
    IReadOnlyList<SalesLineDto> Lines);

public sealed record ReceiptAllocationRequest(Guid DocumentId, decimal Amount);

public sealed record CreateCustomerReceiptRequest(Guid CustomerId, Guid MoneyAccountId, DateOnly? Date, decimal Amount, string? Reference, string? Note,
    IReadOnlyList<ReceiptAllocationRequest>? Allocations = null);

public sealed record CustomerReceiptDto(Guid Id, string Number, Guid CustomerId, string Customer, DateOnly Date, Guid MoneyAccountId, decimal Amount, string? Reference,
    bool Voided, IReadOnlyList<ReceiptAllocationRequest> Allocations);

public sealed record CustomerStatementRowDto(DateOnly Date, string Number, string SourceType, decimal Debit, decimal Credit, decimal Balance, DateOnly? DueDate);

public sealed record CustomerStatementDto(Guid CustomerId, string Customer, string? TaxNumber, decimal Balance, decimal Overdue, IReadOnlyList<CustomerStatementRowDto> Rows);

public sealed record SalesDocResult(bool Success, string? ErrorCode, string? ErrorMessage, Guid? Id = null, string? Number = null)
{
    public static SalesDocResult Ok(Guid id, string? number = null) => new(true, null, null, id, number);

    public static SalesDocResult Fail(string code, string message) => new(false, code, message);
}

public static class SalesTargetApi
{
    /// <summary>GET ?year= → <see cref="SalesTargetRowDto"/> per branch and month; PUT <see cref="SaveSalesTargetRequest"/>.</summary>
    public const string Targets = "/api/v1/sales/targets";
}

/// <param name="BranchId">Null = the whole company (POS sales of every branch + sales documents).</param>
/// <param name="Actual">Net sales (without VAT): POS sales and invoices, minus returns and credit notes.</param>
public sealed record SalesTargetRowDto(Guid? BranchId, int Year, int Month, decimal Target, decimal Actual, decimal Percent);

public sealed record SaveSalesTargetRequest(Guid? BranchId, int Year, int Month, decimal Amount);
