using ErpPos.SharedKernel;

namespace ErpPos.Treasury.Domain;

/// <summary>Kinds of money accounts (PLAN decision 12: one money path).</summary>
public enum MoneyAccountKind
{
    /// <summary>Safe / petty cash in the office.</summary>
    Cash = 0,

    Bank = 1,

    /// <summary>M-Pesa, e-Mola merchant wallets.</summary>
    MobileMoney = 2,

    /// <summary>A till's cash drawer (made when the till first opens a shift).</summary>
    Drawer = 3,
}

/// <summary>A bank, cash, mobile-money account or till drawer. Its balance is the sum of its movements.</summary>
public sealed class MoneyAccount : Entity
{
    private MoneyAccount()
    {
    }

    public MoneyAccount(string code, string name, MoneyAccountKind kind)
    {
        Code = code;
        Name = name;
        Kind = kind;
        IsActive = true;
    }

    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public MoneyAccountKind Kind { get; set; }

    /// <summary>Null = company-wide (head-office bank account).</summary>
    public Guid? BranchId { get; set; }

    /// <summary>For a drawer: the till it belongs to.</summary>
    public Guid? TillId { get; set; }

    public string? BankName { get; set; }

    public string? AccountNumber { get; set; }

    public string Currency { get; set; } = "MZN";

    public bool IsActive { get; set; }

    public string? Note { get; set; }
}

public enum MoneyDirection
{
    In = 0,
    Out = 1,
}

/// <summary>What a movement is (fixed list, never free text).</summary>
public enum MoneyKind
{
    Opening = 0,
    PosSale = 1,
    PosRefund = 2,
    PosVoid = 3,
    CashIn = 4,
    CashDrop = 5,
    Expense = 6,
    Receipt = 7,
    Payment = 8,
    Transfer = 9,

    /// <summary>Counted cash above / below what was expected at a shift close.</summary>
    OverShort = 10,

    /// <summary>The float typed at shift open differs from what the drawer held.</summary>
    FloatAdjust = 11,

    /// <summary>Paid to a supplier (Purchases); back in when the payment is voided.</summary>
    SupplierPayment = 12,

    /// <summary>Received from a customer against invoices (Sales, Phase 3).</summary>
    CustomerReceipt = 13,

    /// <summary>Advance paid to an employee (staff advances account until settled).</summary>
    StaffAdvance = 14,

    /// <summary>Unused part of an advance given back.</summary>
    AdvanceReturn = 15,

    /// <summary>Net pay to an employee (payroll net payable goes down).</summary>
    PayrollPayment = 16,

    /// <summary>IRPS withheld paid to the state.</summary>
    IrpsPayment = 17,

    /// <summary>INSS contributions paid to the state.</summary>
    InssPayment = 18,
}

/// <summary>
/// The one record that moves a money balance. POS payments, refunds, cash in / drops / expenses,
/// receipts, payments and transfers all create movements; nothing edits a balance directly.
/// </summary>
public sealed class MoneyMovement : Entity
{
    private MoneyMovement()
    {
    }

    public MoneyMovement(Guid accountId, DateOnly businessDate, DateTime postedAtUtc, MoneyDirection direction, MoneyKind kind, decimal amount,
        string sourceType, Guid sourceId)
    {
        AccountId = accountId;
        BusinessDate = businessDate;
        PostedAtUtc = postedAtUtc;
        Direction = direction;
        Kind = kind;
        Amount = amount;
        SourceType = sourceType;
        SourceId = sourceId;
    }

    public Guid AccountId { get; private set; }

    public DateOnly BusinessDate { get; private set; }

    public DateTime PostedAtUtc { get; private set; }

    public MoneyDirection Direction { get; private set; }

    public MoneyKind Kind { get; private set; }

    /// <summary>Always positive; <see cref="Direction"/> gives the sign.</summary>
    public decimal Amount { get; private set; }

    /// <summary>The document that made it ("pos_sale", "cash_session", "cash_receipt", …).</summary>
    public string SourceType { get; private set; } = string.Empty;

    public Guid SourceId { get; private set; }

    /// <summary>The till shift (cash session) it belongs to, for drawer movements.</summary>
    public Guid? SessionId { get; set; }

    public Guid? PaymentMethodId { get; set; }

    /// <summary>Document number (sale, receipt, transfer…).</summary>
    public string? Number { get; set; }

    public string? Reference { get; set; }

    public string? Counterparty { get; set; }

    public string? Category { get; set; }

    /// <summary>Cost centre of the other side (the expense or income booked against this money), when given.</summary>
    public Guid? CostCentreId { get; set; }

    public string? Note { get; set; }

    public Guid? UserId { get; set; }

    public Guid? ReversalOfId { get; set; }

    /// <summary>Both legs of a transfer share this id.</summary>
    public Guid? TransferId { get; set; }

    public decimal SignedAmount => Direction == MoneyDirection.In ? Amount : -Amount;
}

public enum CashSessionStatus
{
    Open = 0,
    Closed = 1,
}

/// <summary>
/// A cash session on a drawer = a POS shift (PLAN decision 12): opening float, sales, cash in /
/// drops / expenses, counted close with over / short. One open session per till; other cashiers join it.
/// </summary>
public sealed class CashSession : Entity
{
    private CashSession()
    {
    }

    public CashSession(Guid accountId, Guid branchId, Guid? tillId, DateOnly businessDate, DateTime openedAtUtc, Guid? openedBy, decimal openingFloat)
    {
        AccountId = accountId;
        BranchId = branchId;
        TillId = tillId;
        BusinessDate = businessDate;
        OpenedAtUtc = openedAtUtc;
        OpenedBy = openedBy;
        OpeningFloat = openingFloat;
        Status = CashSessionStatus.Open;
    }

    public string Number { get; set; } = string.Empty;

    public Guid AccountId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid? TillId { get; private set; }

    public DateOnly BusinessDate { get; private set; }

    public DateTime OpenedAtUtc { get; private set; }

    public Guid? OpenedBy { get; private set; }

    public decimal OpeningFloat { get; private set; }

    public CashSessionStatus Status { get; set; }

    public DateTime? ClosedAtUtc { get; set; }

    public Guid? ClosedBy { get; set; }

    public decimal ExpectedCash { get; set; }

    public decimal CountedCash { get; set; }

    /// <summary>Counted − expected (negative = short).</summary>
    public decimal Difference { get; set; }

    public string? Note { get; set; }

    /// <summary>Optional count by note / coin ("1000:3,500:2,…").</summary>
    public string? CountDetail { get; set; }
}

/// <summary>A branch's business day closed (all its shifts closed first). Sales and new shifts for that day are refused until reopened.</summary>
public sealed class DayClose : Entity
{
    private DayClose()
    {
    }

    public DayClose(Guid branchId, DateOnly businessDate, DateTime closedAtUtc, Guid? closedBy)
    {
        BranchId = branchId;
        BusinessDate = businessDate;
        ClosedAtUtc = closedAtUtc;
        ClosedBy = closedBy;
    }

    public Guid BranchId { get; private set; }

    public DateOnly BusinessDate { get; private set; }

    public DateTime ClosedAtUtc { get; private set; }

    public Guid? ClosedBy { get; private set; }

    public int SessionCount { get; set; }

    public decimal ExpectedCash { get; set; }

    public decimal CountedCash { get; set; }

    public decimal Difference { get; set; }

    public string? Note { get; set; }

    public DateTime? ReopenedAtUtc { get; set; }

    public Guid? ReopenedBy { get; set; }
}
