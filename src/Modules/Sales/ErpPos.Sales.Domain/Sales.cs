using ErpPos.SharedKernel;

namespace ErpPos.Sales.Domain;

/// <summary>How a payment method moves money (erp-saas: cash, card, M-Pesa, bank transfer, credit).</summary>
public enum PaymentKind
{
    Cash = 0,
    Card = 1,
    MobileMoney = 2,
    BankTransfer = 3,

    /// <summary>Not money in: the amount goes on the customer's account (receivable).</summary>
    Credit = 4,
}

/// <summary>A way to pay at the POS; configurable data instead of hard-coded methods (PHASE-02).</summary>
public sealed class PaymentMethod : Entity
{
    private PaymentMethod()
    {
    }

    public PaymentMethod(string code, string name, PaymentKind kind)
    {
        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        Kind = kind;
        IsActive = true;
    }

    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public PaymentKind Kind { get; set; }

    /// <summary>Ask for a reference (card slip, M-Pesa transaction id).</summary>
    public bool NeedsReference { get; set; }

    public int Sort { get; set; }

    public bool IsActive { get; set; }

    /// <summary>Money account the payments go to (card terminal bank, M-Pesa wallet); cash always goes to the till's drawer.</summary>
    public Guid? AccountId { get; set; }
}

public enum PriceLevelKind
{
    /// <summary>Discount in percent off the price.</summary>
    Percent = 0,

    /// <summary>Discount as an amount off each unit.</summary>
    Amount = 1,
}

/// <summary>Customer price level (erp-saas price levels: a named discount given to some customers).</summary>
public sealed class PriceLevel : Entity
{
    private PriceLevel()
    {
    }

    public PriceLevel(string name, PriceLevelKind kind, decimal value)
    {
        Name = name.Trim();
        Kind = kind;
        Value = value;
        IsActive = true;
    }

    public string Name { get; set; } = string.Empty;

    public PriceLevelKind Kind { get; set; }

    public decimal Value { get; set; }

    public bool IsActive { get; set; }
}

/// <summary>Optional price of a product (or variant) in one branch, overriding the product price (PLAN decision 15).</summary>
public sealed class BranchPrice : Entity
{
    private BranchPrice()
    {
    }

    public BranchPrice(Guid branchId, Guid productId, Guid variantId, decimal price)
    {
        BranchId = branchId;
        ProductId = productId;
        VariantId = variantId;
        Price = price;
    }

    public Guid BranchId { get; private set; }

    public Guid ProductId { get; private set; }

    /// <summary><see cref="Guid.Empty"/> = the product (all variants without their own branch price).</summary>
    public Guid VariantId { get; private set; }

    public decimal Price { get; set; }
}

/// <summary>A customer (basic, go-live core): NUIT, contacts, price level and credit terms.</summary>
public sealed class Customer : Entity
{
    private Customer()
    {
    }

    public Customer(string code, string name)
    {
        Code = code;
        Name = name.Trim();
        IsActive = true;
    }

    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>NUIT.</summary>
    public string? TaxNumber { get; set; }

    public string? Phone { get; set; }

    public string? Email { get; set; }

    public string? Address { get; set; }

    /// <summary>0 = no amount limit (overdue invoices still block, as in erp-saas).</summary>
    public decimal CreditLimit { get; set; }

    /// <summary>Days to pay a credit sale.</summary>
    public int CreditDays { get; set; } = 30;

    public Guid? PriceLevelId { get; set; }

    /// <summary>The walk-in "Consumidor final" customer: never buys on credit.</summary>
    public bool IsWalkIn { get; set; }

    public bool IsActive { get; set; }

    public string? Note { get; set; }
}

/// <summary>
/// Customer account (receivable) ledger: a credit sale is a debit, a return or a payment a credit.
/// Outstanding = Σ debit − Σ credit. Never edited: corrections are new entries.
/// </summary>
public sealed class CustomerEntry : Entity, INotAudited
{
    private CustomerEntry()
    {
    }

    public CustomerEntry(Guid customerId, DateOnly date, DateOnly? dueDate, string sourceType, Guid sourceId, string number, decimal debit, decimal credit)
    {
        CustomerId = customerId;
        Date = date;
        DueDate = dueDate;
        SourceType = sourceType;
        SourceId = sourceId;
        Number = number;
        Debit = debit;
        Credit = credit;
    }

    public Guid CustomerId { get; private set; }

    public DateOnly Date { get; private set; }

    public DateOnly? DueDate { get; private set; }

    public string SourceType { get; private set; } = string.Empty;

    public Guid SourceId { get; private set; }

    public string Number { get; private set; } = string.Empty;

    public decimal Debit { get; private set; }

    public decimal Credit { get; private set; }
}

/// <summary>
/// A POS till: a paired PC of kind POS, in one branch, with a short till number used in its
/// document series ("#PDV2-00008") and the warehouse it sells from by default.
/// </summary>
public sealed class Till : Entity
{
    private Till()
    {
    }

    public Till(Guid pairedDeviceId, Guid branchId, string code, string name)
    {
        PairedDeviceId = pairedDeviceId;
        BranchId = branchId;
        Code = code;
        Name = name;
        IsActive = true;
    }

    /// <summary>The paired PC (Identity device) that is this till.</summary>
    public Guid PairedDeviceId { get; private set; }

    public Guid BranchId { get; set; }

    /// <summary>Short number, unique per installation ("1", "2", …).</summary>
    public string Code { get; private set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public Guid? WarehouseId { get; set; }

    public bool IsActive { get; set; }
}

/// <summary>POS document types (erp-saas): each has its own series per till.</summary>
public enum PosDocumentType
{
    /// <summary>#PDV — paid now (one or more payment methods).</summary>
    CashSale = 0,

    /// <summary>#CRD — on the customer's account; customer required, credit limit checked.</summary>
    CreditSale = 1,

    /// <summary>#INT — stock used inside the business, at cost price, no payment.</summary>
    Internal = 2,

    /// <summary>#DEV — goods returned against an earlier sale; stock back, money or account credit back.</summary>
    Return = 3,
}

public enum PosSaleStatus
{
    Completed = 0,

    /// <summary>Cancelled: stock movements reversed, payments and account entries undone.</summary>
    Voided = 1,
}

/// <summary>A POS document (sale, credit sale, internal consumption or return).</summary>
public sealed class PosSale : Entity
{
    private PosSale()
    {
    }

    public PosSale(PosDocumentType type, Guid branchId, Guid tillId, Guid warehouseId, DateOnly businessDate, DateTime soldAtUtc, Guid? userId)
    {
        DocumentType = type;
        BranchId = branchId;
        TillId = tillId;
        WarehouseId = warehouseId;
        BusinessDate = businessDate;
        SoldAtUtc = soldAtUtc;
        UserId = userId;
    }

    public string Number { get; set; } = string.Empty;

    public PosDocumentType DocumentType { get; private set; }

    public PosSaleStatus Status { get; set; }

    public Guid BranchId { get; private set; }

    public Guid TillId { get; private set; }

    /// <summary>Default warehouse of the sale; each line keeps its own.</summary>
    public Guid WarehouseId { get; private set; }

    public Guid? CustomerId { get; set; }

    public DateOnly BusinessDate { get; private set; }

    public DateTime SoldAtUtc { get; private set; }

    public Guid? UserId { get; private set; }

    /// <summary>The till shift (treasury cash session) it was sold in.</summary>
    public Guid? ShiftId { get; set; }

    /// <summary>When stock already left with another document (restaurant order sent to the kitchen): that document. Null = this sale.</summary>
    public string? StockSourceType { get; set; }

    public Guid? StockSourceId { get; set; }

    /// <summary>Σ line net (without tax, after discounts).</summary>
    public decimal NetTotal { get; set; }

    public decimal TaxTotal { get; set; }

    /// <summary>Discount given on the whole cart (amount, spread over the lines).</summary>
    public decimal CartDiscount { get; set; }

    /// <summary>Amount due: Σ line totals (tax included).</summary>
    public decimal Total { get; set; }

    public decimal Tip { get; set; }

    /// <summary>Money taken (Σ payments, credit excluded).</summary>
    public decimal Paid { get; set; }

    public decimal Change { get; set; }

    /// <summary>Cost of goods at the average cost when the stock left.</summary>
    public decimal CostTotal { get; set; }

    public DateOnly? CreditDueDate { get; set; }

    /// <summary>Id made by the till for this sale: a retried or offline-uploaded sale is never saved twice.</summary>
    public Guid ClientOrderId { get; set; }

    /// <summary>For returns: the sale the goods came from.</summary>
    public Guid? OriginalSaleId { get; set; }

    public string? Note { get; set; }

    public Guid? DiscountApprovalId { get; set; }

    public Guid? CreditApprovalId { get; set; }

    public Guid? NegativeApprovalId { get; set; }

    public DateTime? VoidedAtUtc { get; set; }

    public Guid? VoidedBy { get; set; }

    public string? VoidReason { get; set; }

    public Guid? VoidApprovalId { get; set; }
}

public sealed class PosSaleLine : Entity, INotAudited
{
    private PosSaleLine()
    {
    }

    /// <summary>A line that keeps the id of the restaurant order line it bills (its stock movements carry that id).</summary>
    public PosSaleLine(Guid id, Guid saleId, int lineNo, Guid productId, Guid? variantId, string code, string description, decimal qty, Guid unitId, Guid warehouseId)
        : this(saleId, lineNo, productId, variantId, code, description, qty, unitId, warehouseId) => Id = id;

    public PosSaleLine(Guid saleId, int lineNo, Guid productId, Guid? variantId, string code, string description, decimal qty, Guid unitId, Guid warehouseId)
    {
        SaleId = saleId;
        LineNo = lineNo;
        ProductId = productId;
        VariantId = variantId;
        Code = code;
        Description = description;
        Qty = qty;
        UnitId = unitId;
        WarehouseId = warehouseId;
    }

    public Guid SaleId { get; private set; }

    public int LineNo { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid? VariantId { get; private set; }

    public string Code { get; private set; } = string.Empty;

    /// <summary>Name as sold (with variant and options), kept even if the product is renamed.</summary>
    public string Description { get; private set; } = string.Empty;

    public decimal Qty { get; private set; }

    public Guid UnitId { get; private set; }

    public Guid WarehouseId { get; private set; }

    /// <summary>Price per unit as charged (options included; tax included when <see cref="PriceIncludesTax"/>).</summary>
    public decimal UnitPrice { get; set; }

    public bool PriceIncludesTax { get; set; }

    /// <summary>Line discount + its share of the cart discount (same tax basis as the price).</summary>
    public decimal Discount { get; set; }

    public decimal NetAmount { get; set; }

    public decimal TaxAmount { get; set; }

    /// <summary>Net + tax.</summary>
    public decimal Total { get; set; }

    public decimal CostAmount { get; set; }

    /// <summary>Chosen options and substitutions, as sent (for the receipt and kitchen).</summary>
    public string? OptionsJson { get; set; }

    /// <summary>For return lines: the sale line returned.</summary>
    public Guid? OriginalLineId { get; set; }

    /// <summary>On sale lines: quantity returned so far (a line can't be returned twice).</summary>
    public decimal ReturnedQty { get; set; }
}

/// <summary>Tax of a line per tax code (VAT is reported by code from these).</summary>
public sealed class PosSaleTax : Entity, INotAudited
{
    private PosSaleTax()
    {
    }

    public PosSaleTax(Guid saleId, Guid lineId, Guid taxCodeId, string code, decimal ratePercent, decimal baseAmount, decimal taxAmount)
    {
        SaleId = saleId;
        LineId = lineId;
        TaxCodeId = taxCodeId;
        Code = code;
        RatePercent = ratePercent;
        BaseAmount = baseAmount;
        TaxAmount = taxAmount;
    }

    public Guid SaleId { get; private set; }

    public Guid LineId { get; private set; }

    public Guid TaxCodeId { get; private set; }

    public string Code { get; private set; } = string.Empty;

    public decimal RatePercent { get; private set; }

    public decimal BaseAmount { get; private set; }

    public decimal TaxAmount { get; private set; }
}

public sealed class PosPayment : Entity, INotAudited
{
    private PosPayment()
    {
    }

    public PosPayment(Guid saleId, Guid paymentMethodId, PaymentKind kind, decimal amount)
    {
        SaleId = saleId;
        PaymentMethodId = paymentMethodId;
        Kind = kind;
        Amount = amount;
    }

    public Guid SaleId { get; private set; }

    public Guid PaymentMethodId { get; private set; }

    public PaymentKind Kind { get; private set; }

    /// <summary>Amount kept (cash: what was handed over minus change).</summary>
    public decimal Amount { get; private set; }

    public string? Reference { get; set; }
}

/// <summary>POS settings (one row).</summary>
public sealed class PosSettings : Entity
{
    /// <summary>Discounts above this percent of the cart need "pos.discount.over_limit" (erp-saas default 10).</summary>
    public decimal MaxDiscountPercent { get; set; } = 10;

    /// <summary>The "Consumidor final" customer used when a cash sale names none.</summary>
    public Guid? WalkInCustomerId { get; set; }
}

/// <summary>Kind of fiscal invoice issued from a POS document.</summary>
public enum InvoiceKind
{
    /// <summary>FT — fatura: from a credit sale, paid later.</summary>
    Invoice = 0,

    /// <summary>FR — fatura-recibo: from a cash sale, already paid (customer with NUIT asked for it).</summary>
    InvoiceReceipt = 1,
}

public enum InvoiceStatus
{
    Issued = 0,

    /// <summary>Its POS document was voided.</summary>
    Voided = 1,
}

/// <summary>
/// A named-customer invoice for a POS document (PHASE-02 go-live core). It carries no money or stock
/// of its own: the POS document already posted those. Customer name, NUIT and address are kept as
/// they were when issued. One invoice per document.
/// </summary>
public sealed class Invoice : Entity
{
    private Invoice()
    {
    }

    public Invoice(InvoiceKind kind, string number, Guid saleId, Guid customerId, DateOnly date, DateTime issuedAtUtc)
    {
        Kind = kind;
        Number = number;
        SaleId = saleId;
        CustomerId = customerId;
        Date = date;
        IssuedAtUtc = issuedAtUtc;
    }

    public InvoiceKind Kind { get; private set; }

    public string Number { get; private set; } = string.Empty;

    public InvoiceStatus Status { get; set; }

    public Guid SaleId { get; private set; }

    public string SaleNumber { get; set; } = string.Empty;

    public Guid BranchId { get; set; }

    public Guid CustomerId { get; private set; }

    public string CustomerName { get; set; } = string.Empty;

    public string? CustomerTaxNumber { get; set; }

    public string? CustomerAddress { get; set; }

    public DateOnly Date { get; private set; }

    public DateOnly? DueDate { get; set; }

    public decimal NetTotal { get; set; }

    public decimal TaxTotal { get; set; }

    public decimal Total { get; set; }

    public DateTime IssuedAtUtc { get; private set; }

    public Guid? IssuedBy { get; set; }

    public DateTime? VoidedAtUtc { get; set; }
}
