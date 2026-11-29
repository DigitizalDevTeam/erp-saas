using ErpPos.SharedKernel;

namespace ErpPos.Purchases.Domain;

/// <summary>A supplier (erp-saas "vendor").</summary>
public sealed class Vendor : Entity
{
    private Vendor()
    {
    }

    public Vendor(string code, string name)
    {
        Code = code;
        Name = name;
        IsActive = true;
    }

    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>NUIT.</summary>
    public string? TaxNumber { get; set; }

    public string? Phone { get; set; }

    public string? Email { get; set; }

    public string? Address { get; set; }

    /// <summary>Days to pay a bill (due date = bill date + days).</summary>
    public int PaymentDays { get; set; } = 30;

    public bool IsActive { get; set; }

    public string? Note { get; set; }
}

/// <summary>One purchase document model (PHASE-03): every type shares header, lines and taxes; conversions are links.</summary>
public enum PurchaseDocType
{
    Quotation = 0,
    Proforma = 1,
    Order = 2,

    /// <summary>Goods received: the only purchase stock-in.</summary>
    GoodsReceived = 3,

    /// <summary>Supplier invoice: what we owe.</summary>
    Bill = 4,

    /// <summary>Supplier credit note: reduces what we owe.</summary>
    BillCredit = 5,

    /// <summary>Supplier debit note: adds to what we owe.</summary>
    DebitNote = 6,
}

public enum PurchaseDocStatus
{
    /// <summary>Being prepared; editable, no number yet, no effect.</summary>
    Draft = 0,

    /// <summary>Issued (numbered): stock / books / supplier account done.</summary>
    Open = 1,

    /// <summary>Fully received, billed or paid.</summary>
    Closed = 2,

    Voided = 3,
}

public sealed class PurchaseDocument : Entity
{
    private PurchaseDocument()
    {
    }

    public PurchaseDocument(PurchaseDocType type, Guid vendorId, DateOnly date)
    {
        Type = type;
        VendorId = vendorId;
        Date = date;
    }

    public PurchaseDocType Type { get; private set; }

    /// <summary>Empty while a draft.</summary>
    public string Number { get; set; } = string.Empty;

    public PurchaseDocStatus Status { get; set; }

    public Guid VendorId { get; set; }

    public Guid? BranchId { get; set; }

    /// <summary>Goods received: where the goods went in.</summary>
    public Guid? WarehouseId { get; set; }

    public DateOnly Date { get; set; }

    public DateOnly? DueDate { get; set; }

    /// <summary>The supplier's own document number (their invoice number on a bill).</summary>
    public string? SupplierReference { get; set; }

    /// <summary>The document this one was converted from.</summary>
    public Guid? SourceDocumentId { get; set; }

    public string? Note { get; set; }

    public decimal NetTotal { get; set; }

    public decimal TaxTotal { get; set; }

    public decimal Total { get; set; }

    public DateTime? IssuedAtUtc { get; set; }

    public Guid? IssuedBy { get; set; }

    public DateTime? VoidedAtUtc { get; set; }

    public string? VoidReason { get; set; }

    /// <summary>+1 adds to what we owe (bill, debit note), −1 reduces it (credit note), 0 no money effect.</summary>
    public int PayableSign => Type switch
    {
        PurchaseDocType.Bill or PurchaseDocType.DebitNote => 1,
        PurchaseDocType.BillCredit => -1,
        _ => 0,
    };
}

/// <summary>One line; prices are without VAT (purchases).</summary>
public sealed class PurchaseLine : Entity, INotAudited
{
    private PurchaseLine()
    {
    }

    public PurchaseLine(Guid documentId, int lineNo, string description, decimal qty, decimal unitCost)
    {
        DocumentId = documentId;
        LineNo = lineNo;
        Description = description;
        Qty = qty;
        UnitCost = unitCost;
    }

    public Guid DocumentId { get; private set; }

    public int LineNo { get; private set; }

    /// <summary>Null = a free-text line (a service, freight …).</summary>
    public Guid? ProductId { get; set; }

    public Guid? VariantId { get; set; }

    public string Description { get; set; } = string.Empty;

    public decimal Qty { get; set; }

    public Guid? UnitId { get; set; }

    public decimal UnitCost { get; set; }

    public decimal Discount { get; set; }

    public decimal NetAmount { get; set; }

    public decimal TaxAmount { get; set; }

    public decimal Total { get; set; }

    /// <summary>The product keeps stock: goods received takes it in; a bill posts it against goods received not invoiced.</summary>
    public bool IsStock { get; set; }

    /// <summary>The line of the source document (order line for goods received, received line for a bill).</summary>
    public Guid? SourceLineId { get; set; }

    public string? LotNo { get; set; }

    public DateOnly? ExpiryDate { get; set; }

    /// <summary>Serials, one per line of text.</summary>
    public string? Serials { get; set; }
}

public sealed class PurchaseTax : Entity, INotAudited
{
    private PurchaseTax()
    {
    }

    public PurchaseTax(Guid documentId, Guid lineId, Guid taxCodeId, string code, decimal ratePercent, decimal baseAmount, decimal taxAmount)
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

/// <summary>Supplier account: credit = we owe (bill, debit note), debit = paid or credited. Balances are sums, never edited.</summary>
public sealed class VendorEntry : Entity, INotAudited
{
    private VendorEntry()
    {
    }

    public VendorEntry(Guid vendorId, DateOnly date, DateOnly? dueDate, string sourceType, Guid sourceId, string number, decimal debit, decimal credit)
    {
        VendorId = vendorId;
        Date = date;
        DueDate = dueDate;
        SourceType = sourceType;
        SourceId = sourceId;
        Number = number;
        Debit = debit;
        Credit = credit;
    }

    public Guid VendorId { get; private set; }

    public DateOnly Date { get; private set; }

    public DateOnly? DueDate { get; private set; }

    public string SourceType { get; private set; } = string.Empty;

    public Guid SourceId { get; private set; }

    public string Number { get; private set; } = string.Empty;

    public decimal Debit { get; private set; }

    public decimal Credit { get; private set; }
}

/// <summary>Money paid to a supplier from a treasury account, allocated to bills.</summary>
public sealed class SupplierPayment : Entity
{
    private SupplierPayment()
    {
    }

    public SupplierPayment(string number, Guid vendorId, DateOnly date, Guid moneyAccountId, decimal amount)
    {
        Number = number;
        VendorId = vendorId;
        Date = date;
        MoneyAccountId = moneyAccountId;
        Amount = amount;
    }

    public string Number { get; private set; } = string.Empty;

    public Guid VendorId { get; private set; }

    public DateOnly Date { get; private set; }

    public Guid MoneyAccountId { get; private set; }

    public decimal Amount { get; private set; }

    public string? Reference { get; set; }

    public string? Note { get; set; }

    public DateTime? VoidedAtUtc { get; set; }
}

public sealed class PaymentAllocation : Entity, INotAudited
{
    private PaymentAllocation()
    {
    }

    public PaymentAllocation(Guid paymentId, Guid documentId, decimal amount)
    {
        PaymentId = paymentId;
        DocumentId = documentId;
        Amount = amount;
    }

    public Guid PaymentId { get; private set; }

    public Guid DocumentId { get; private set; }

    public decimal Amount { get; private set; }
}

/// <summary>What an expense is for (rent, fuel, electricity …); its account comes from the account mapping (per category).</summary>
public sealed class ExpenseCategory : Entity
{
    private ExpenseCategory()
    {
    }

    public ExpenseCategory(string name)
    {
        Name = name;
        IsActive = true;
    }

    public string Name { get; set; } = string.Empty;

    public bool IsActive { get; set; }
}

public enum ExpenseStatus
{
    Posted = 0,
    Voided = 1,
}

/// <summary>
/// A direct expense (PHASE-03 module 9): paid now from a treasury account, or owed to a supplier
/// (on their account). Numbered DSP; voided, never edited. No project / task fields (D24).
/// </summary>
public sealed class Expense : Entity
{
    private Expense()
    {
    }

    public Expense(string number, DateOnly date, Guid categoryId, string description, decimal netAmount)
    {
        Number = number;
        Date = date;
        CategoryId = categoryId;
        Description = description;
        NetAmount = netAmount;
    }

    public string Number { get; private set; } = string.Empty;

    public DateOnly Date { get; private set; }

    public Guid CategoryId { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public Guid? BranchId { get; set; }

    /// <summary>Who was paid / is owed (required when not paid now).</summary>
    public Guid? VendorId { get; set; }

    /// <summary>The supplier's invoice / receipt number.</summary>
    public string? Reference { get; set; }

    public decimal NetAmount { get; private set; }

    public Guid? TaxCodeId { get; set; }

    public decimal TaxRate { get; set; }

    public decimal TaxAmount { get; set; }

    public decimal Total { get; set; }

    /// <summary>Paid now from this treasury account; null = on the supplier's account.</summary>
    public Guid? PaidFromAccountId { get; set; }

    public ExpenseStatus Status { get; set; }

    public DateTime? VoidedAtUtc { get; set; }

    public string? VoidReason { get; set; }
}
