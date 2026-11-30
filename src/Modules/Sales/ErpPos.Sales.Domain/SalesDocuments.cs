using ErpPos.SharedKernel;

namespace ErpPos.Sales.Domain;

/// <summary>One sales document model (PHASE-03): every type shares header, lines and taxes; conversions are links.</summary>
public enum SalesDocType
{
    Quotation = 0,
    Proforma = 1,
    Proposal = 2,

    /// <summary>Fatura: what the customer owes; takes stock when the goods go now (no delivery note).</summary>
    Invoice = 3,

    /// <summary>Guia de remessa: the goods leave (stock out).</summary>
    DeliveryNote = 4,

    /// <summary>Nota de crédito: reduces what the customer owes; may bring goods back.</summary>
    CreditNote = 5,
}

public enum SalesDocStatus
{
    Draft = 0,
    Open = 1,
    Closed = 2,
    Voided = 3,
}

public sealed class SalesDocument : Entity
{
    private SalesDocument()
    {
    }

    public SalesDocument(SalesDocType type, Guid customerId, DateOnly date)
    {
        Type = type;
        CustomerId = customerId;
        Date = date;
    }

    public SalesDocType Type { get; private set; }

    public string Number { get; set; } = string.Empty;

    public SalesDocStatus Status { get; set; }

    public Guid CustomerId { get; set; }

    public Guid? BranchId { get; set; }

    /// <summary>Where goods leave from (delivery note, or an invoice / credit note that moves stock).</summary>
    public Guid? WarehouseId { get; set; }

    public DateOnly Date { get; set; }

    /// <summary>Invoice: pay by. Quotation / proforma / proposal: valid until.</summary>
    public DateOnly? DueDate { get; set; }

    /// <summary>The customer's order number.</summary>
    public string? CustomerReference { get; set; }

    public Guid? SourceDocumentId { get; set; }

    public string? Note { get; set; }

    /// <summary>Invoice: the goods go now (stock out with the invoice). Credit note: the goods come back.</summary>
    public bool MovesStock { get; set; }

    public decimal NetTotal { get; set; }

    public decimal TaxTotal { get; set; }

    public decimal Total { get; set; }

    public DateTime? IssuedAtUtc { get; set; }

    public Guid? IssuedBy { get; set; }

    public DateTime? VoidedAtUtc { get; set; }

    public string? VoidReason { get; set; }

    /// <summary>+1 the customer owes more (invoice), −1 less (credit note), 0 no account effect.</summary>
    public int ReceivableSign => Type switch
    {
        SalesDocType.Invoice => 1,
        SalesDocType.CreditNote => -1,
        _ => 0,
    };
}

public sealed class SalesDocLine : Entity, INotAudited
{
    private SalesDocLine()
    {
    }

    public SalesDocLine(Guid documentId, int lineNo, string description, decimal qty, decimal unitPrice)
    {
        DocumentId = documentId;
        LineNo = lineNo;
        Description = description;
        Qty = qty;
        UnitPrice = unitPrice;
    }

    public Guid DocumentId { get; private set; }

    public int LineNo { get; private set; }

    public Guid? ProductId { get; set; }

    public Guid? VariantId { get; set; }

    public string Description { get; set; } = string.Empty;

    public decimal Qty { get; set; }

    public Guid? UnitId { get; set; }

    public decimal UnitPrice { get; set; }

    public bool PriceIncludesTax { get; set; }

    public decimal Discount { get; set; }

    public decimal NetAmount { get; set; }

    public decimal TaxAmount { get; set; }

    public decimal Total { get; set; }

    public bool IsStock { get; set; }

    /// <summary>Cost of the goods when they left (filled when stock moves).</summary>
    public decimal CostAmount { get; set; }

    public Guid? SourceLineId { get; set; }
}

public sealed class SalesDocTax : Entity, INotAudited
{
    private SalesDocTax()
    {
    }

    public SalesDocTax(Guid documentId, Guid lineId, Guid taxCodeId, string code, decimal ratePercent, decimal baseAmount, decimal taxAmount)
    {
        DocumentId = documentId;
        LineId = lineId;
        TaxCodeId = taxCodeId;
        Code = code;
        RatePercent = ratePercent;
        BaseAmount = baseAmount;
        TaxAmount = taxAmount;
    }

    public Guid DocumentId { get; private set; }

    public Guid LineId { get; private set; }

    public Guid TaxCodeId { get; private set; }

    public string Code { get; private set; } = string.Empty;

    public decimal RatePercent { get; private set; }

    public decimal BaseAmount { get; private set; }

    public decimal TaxAmount { get; private set; }
}

/// <summary>Money received from a customer into a treasury account, allocated to invoices.</summary>
public sealed class CustomerReceipt : Entity
{
    private CustomerReceipt()
    {
    }

    public CustomerReceipt(string number, Guid customerId, DateOnly date, Guid moneyAccountId, decimal amount)
    {
        Number = number;
        CustomerId = customerId;
        Date = date;
        MoneyAccountId = moneyAccountId;
        Amount = amount;
    }

    public string Number { get; private set; } = string.Empty;

    public Guid CustomerId { get; private set; }

    public DateOnly Date { get; private set; }

    public Guid MoneyAccountId { get; private set; }

    public decimal Amount { get; private set; }

    public string? Reference { get; set; }

    public string? Note { get; set; }

    public DateTime? VoidedAtUtc { get; set; }
}

public sealed class ReceiptAllocation : Entity, INotAudited
{
    private ReceiptAllocation()
    {
    }

    public ReceiptAllocation(Guid receiptId, Guid documentId, decimal amount)
    {
        ReceiptId = receiptId;
        DocumentId = documentId;
        Amount = amount;
    }

    public Guid ReceiptId { get; private set; }

    public Guid DocumentId { get; private set; }

    public decimal Amount { get; private set; }
}

/// <summary>A monthly sales target (net of VAT) for a branch, or for the whole company when the branch is empty.</summary>
public sealed class SalesTarget : Entity
{
    private SalesTarget()
    {
    }

    public SalesTarget(Guid? branchId, int year, int month, decimal amount)
    {
        BranchId = branchId;
        Year = year;
        Month = month;
        Amount = amount;
    }

    public Guid? BranchId { get; private set; }

    public int Year { get; private set; }

    public int Month { get; private set; }

    public decimal Amount { get; set; }
}
