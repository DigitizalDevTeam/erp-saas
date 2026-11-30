using ErpPos.SharedKernel;

namespace ErpPos.Accounting.Domain;

/// <summary>The five account classes (ACCOUNTING §3.2). The class gives the normal balance side.</summary>
public enum AccountClass
{
    Asset = 0,
    Liability = 1,
    Equity = 2,
    Income = 3,
    Expense = 4,
}

/// <summary>
/// One account of the chart (Mozambique PGC-NIRF seeded, editable). Only leaf accounts take postings.
/// Names in other languages live in <see cref="AccountName"/> (no per-language columns, fixes A11).
/// </summary>
public sealed class LedgerAccount : Entity
{
    private LedgerAccount()
    {
    }

    public LedgerAccount(string code, string name, AccountClass accountClass, Guid? parentId, int level)
    {
        Code = code;
        Name = name;
        Class = accountClass;
        ParentId = parentId;
        Level = level;
        IsPostable = true;
        AllowManual = true;
        IsActive = true;
    }

    public string Code { get; set; } = string.Empty;

    /// <summary>Name in the company's main language (Portuguese for the seeded chart).</summary>
    public string Name { get; set; } = string.Empty;

    public AccountClass Class { get; set; }

    public Guid? ParentId { get; set; }

    public int Level { get; set; }

    /// <summary>Leaf accounts only; a header account can't take journal lines.</summary>
    public bool IsPostable { get; set; }

    /// <summary>Manual journals may use it.</summary>
    public bool AllowManual { get; set; }

    /// <summary>Receivable / payable / inventory: only documents post here, never a manual journal.</summary>
    public bool IsControl { get; set; }

    public bool IsActive { get; set; }

    public bool DebitNormal => Class is AccountClass.Asset or AccountClass.Expense;
}

/// <summary>An account's name in another language.</summary>
public sealed class AccountName : Entity, INotAudited
{
    private AccountName()
    {
    }

    public AccountName(Guid accountId, string language, string name)
    {
        AccountId = accountId;
        Language = language;
        Name = name;
    }

    public Guid AccountId { get; private set; }

    /// <summary>Two-letter language code: "en", "pt".</summary>
    public string Language { get; private set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
}

/// <summary>Which book a journal belongs to; its number prefix.</summary>
public enum JournalKind
{
    General = 0,
    Pos = 1,
    Stock = 2,
    Treasury = 3,
    Opening = 4,
    Purchase = 5,

    /// <summary>Year-end closing (results to retained earnings).</summary>
    Closing = 6,
}

public enum JournalStatus
{
    Posted = 0,

    /// <summary>A later journal undoes it (<see cref="Journal.ReversedById"/>).</summary>
    Reversed = 1,
}

/// <summary>
/// A balanced journal (header + lines): the one ledger (fixes A1/A2). Never edited after posting;
/// a correction is a reversal journal pointing at the original.
/// </summary>
public sealed class Journal : Entity, INotAudited
{
    private Journal()
    {
    }

    public Journal(JournalKind kind, DateOnly date, string description, string sourceType, Guid sourceId, DateTime postedAtUtc, Guid? postedBy)
    {
        Kind = kind;
        Date = date;
        Description = description;
        SourceType = sourceType;
        SourceId = sourceId;
        PostedAtUtc = postedAtUtc;
        PostedBy = postedBy;
    }

    /// <summary>Running number from the database (no gaps from failed saves matter: the ledger is the record).</summary>
    public long Seq { get; private set; }

    public JournalKind Kind { get; private set; }

    public DateOnly Date { get; private set; }

    public Guid? BranchId { get; set; }

    public string Description { get; set; } = string.Empty;

    /// <summary>The document that caused it (pos_sale, stock_receipt, cash_session, manual …).</summary>
    public string SourceType { get; private set; } = string.Empty;

    public Guid SourceId { get; private set; }

    /// <summary>Document number shown with it (#PDV1-00001, RT00001 …).</summary>
    public string? Reference { get; set; }

    public JournalStatus Status { get; set; }

    public Guid? ReversalOfId { get; set; }

    public Guid? ReversedById { get; set; }

    public DateTime PostedAtUtc { get; private set; }

    public Guid? PostedBy { get; private set; }

    public decimal Total { get; set; }

    public static string Prefix(JournalKind kind) => kind switch
    {
        JournalKind.Pos => "POS",
        JournalKind.Stock => "INV",
        JournalKind.Treasury => "TRS",
        JournalKind.Opening => "OPN",
        JournalKind.Purchase => "PUR",
        JournalKind.Closing => "CLS",
        _ => "GEN",
    };

    public string Number => $"{Prefix(Kind)}{Seq:D6}";

    /// <summary>Set once by the ledger writer from the journal counter.</summary>
    public void AssignSeq(long seq)
    {
        if (Seq != 0)
        {
            throw new InvalidOperationException("The journal already has its number.");
        }

        Seq = seq;
    }
}

/// <summary>Who a line is about (sub-ledgers come from these, ACCOUNTING §3.5).</summary>
public enum PartyType
{
    Customer = 1,
    Vendor = 2,
    Employee = 3,
}

/// <summary>One side of a journal: debit or credit, never both (checked when posting).</summary>
public sealed class JournalLine : Entity, INotAudited
{
    private JournalLine()
    {
    }

    public JournalLine(Guid journalId, int lineNo, Guid accountId, decimal debit, decimal credit)
    {
        JournalId = journalId;
        LineNo = lineNo;
        AccountId = accountId;
        Debit = debit;
        Credit = credit;
    }

    public Guid JournalId { get; private set; }

    public int LineNo { get; private set; }

    public Guid AccountId { get; private set; }

    public decimal Debit { get; private set; }

    public decimal Credit { get; private set; }

    /// <summary>Date copied from the journal, so balances by period need no join.</summary>
    public DateOnly Date { get; set; }

    public Guid? BranchId { get; set; }

    public Guid? CostCentreId { get; set; }

    public PartyType? PartyType { get; set; }

    public Guid? PartyId { get; set; }

    public Guid? TaxCodeId { get; set; }

    /// <summary>For VAT lines: the taxable amount (VAT Modelo A reads it).</summary>
    public decimal? TaxBase { get; set; }

    public Guid? ProductId { get; set; }

    public string? Description { get; set; }

    /// <summary>The movement / line record it came from.</summary>
    public Guid? SourceLineId { get; set; }
}

/// <summary>
/// Business mapping (ACCOUNTING §3.3): which account a business role uses. Scope null = company
/// default; a scoped row (product, category, payment method, tax code, money account, warehouse,
/// branch) overrides it. Most specific wins.
/// </summary>
public sealed class AccountMapping : Entity
{
    private AccountMapping()
    {
    }

    public AccountMapping(string key, string? scopeType, Guid? scopeId, Guid accountId)
    {
        Key = key;
        ScopeType = scopeType;
        ScopeId = scopeId;
        AccountId = accountId;
    }

    public string Key { get; private set; } = string.Empty;

    public string? ScopeType { get; private set; }

    public Guid? ScopeId { get; private set; }

    public Guid AccountId { get; set; }
}

public enum FiscalYearStatus
{
    Open = 0,

    /// <summary>Closed: results moved to retained earnings, every period closed.</summary>
    Closed = 1,
}

/// <summary>A fiscal year (usually the calendar year in Mozambique) with its twelve periods.</summary>
public sealed class FiscalYear : Entity
{
    private FiscalYear()
    {
    }

    public FiscalYear(string name, DateOnly startDate, DateOnly endDate)
    {
        Name = name;
        StartDate = startDate;
        EndDate = endDate;
    }

    public string Name { get; set; } = string.Empty;

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    public FiscalYearStatus Status { get; set; }

    /// <summary>The journal that moved the year's result to retained earnings.</summary>
    public Guid? ClosingJournalId { get; set; }

    public DateTime? ClosedAtUtc { get; set; }

    public Guid? ClosedBy { get; set; }
}

public enum PeriodStatus
{
    Open = 0,

    /// <summary>Only users with the period-override permission may post (corrections after the month was reviewed).</summary>
    SoftLocked = 1,

    /// <summary>Nobody posts here.</summary>
    Closed = 2,
}

/// <summary>A month of a fiscal year. Posting is refused into a closed period (and a soft-locked one without permission).</summary>
public sealed class FiscalPeriod : Entity
{
    private FiscalPeriod()
    {
    }

    public FiscalPeriod(Guid fiscalYearId, int number, DateOnly startDate, DateOnly endDate)
    {
        FiscalYearId = fiscalYearId;
        Number = number;
        StartDate = startDate;
        EndDate = endDate;
    }

    public Guid FiscalYearId { get; private set; }

    /// <summary>1–12.</summary>
    public int Number { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    public PeriodStatus Status { get; set; }
}

/// <summary>A bank statement imported for a ledger account (bank reconciliation).</summary>
public sealed class BankStatement : Entity
{
    private BankStatement()
    {
    }

    public BankStatement(Guid accountId, DateOnly fromDate, DateOnly toDate, decimal closingBalance, string? fileName)
    {
        AccountId = accountId;
        FromDate = fromDate;
        ToDate = toDate;
        ClosingBalance = closingBalance;
        FileName = fileName;
    }

    public Guid AccountId { get; private set; }

    public DateOnly FromDate { get; private set; }

    public DateOnly ToDate { get; private set; }

    /// <summary>The balance the bank shows at the end of the statement.</summary>
    public decimal ClosingBalance { get; set; }

    public string? FileName { get; private set; }
}

/// <summary>One line of a bank statement; matched to one ledger line of the bank account.</summary>
public sealed class BankStatementLine : Entity, INotAudited
{
    private BankStatementLine()
    {
    }

    public BankStatementLine(Guid statementId, DateOnly date, string description, decimal amount, string? reference)
    {
        StatementId = statementId;
        Date = date;
        Description = description;
        Amount = amount;
        Reference = reference;
    }

    public Guid StatementId { get; private set; }

    public DateOnly Date { get; private set; }

    public string Description { get; private set; } = string.Empty;

    /// <summary>+ money in, − money out (as the bank sees the account).</summary>
    public decimal Amount { get; private set; }

    public string? Reference { get; private set; }

    public Guid? MatchedJournalLineId { get; set; }
}

public enum RecurrenceFrequency
{
    Monthly = 0,
    Quarterly = 1,
    Yearly = 2,
}

/// <summary>A journal posted again and again (rent, insurance, depreciation …) until its end date.</summary>
public sealed class RecurringJournal : Entity
{
    private RecurringJournal()
    {
    }

    public RecurringJournal(string description, RecurrenceFrequency frequency, DateOnly nextDate)
    {
        Description = description;
        Frequency = frequency;
        NextDate = nextDate;
        IsActive = true;
    }

    public string Description { get; set; } = string.Empty;

    public string? Reference { get; set; }

    public RecurrenceFrequency Frequency { get; set; }

    /// <summary>The date of the next journal to post.</summary>
    public DateOnly NextDate { get; set; }

    public DateOnly? EndDate { get; set; }

    public Guid? BranchId { get; set; }

    public bool IsActive { get; set; }

    public DateOnly NextAfter(DateOnly date) => Frequency switch
    {
        RecurrenceFrequency.Quarterly => date.AddMonths(3),
        RecurrenceFrequency.Yearly => date.AddYears(1),
        _ => date.AddMonths(1),
    };
}

public sealed class RecurringJournalLine : Entity, INotAudited
{
    private RecurringJournalLine()
    {
    }

    public RecurringJournalLine(Guid recurringJournalId, int lineNo, Guid accountId, decimal debit, decimal credit)
    {
        RecurringJournalId = recurringJournalId;
        LineNo = lineNo;
        AccountId = accountId;
        Debit = debit;
        Credit = credit;
    }

    public Guid RecurringJournalId { get; private set; }

    public int LineNo { get; private set; }

    public Guid AccountId { get; private set; }

    public decimal Debit { get; private set; }

    public decimal Credit { get; private set; }

    public string? Description { get; set; }
}

/// <summary>A monthly budget amount for an income or expense account (optionally per branch).</summary>
public sealed class BudgetLine : Entity
{
    private BudgetLine()
    {
    }

    public BudgetLine(Guid accountId, Guid? branchId, int year, int month, decimal amount)
    {
        AccountId = accountId;
        BranchId = branchId;
        Year = year;
        Month = month;
        Amount = amount;
    }

    public Guid AccountId { get; private set; }

    public Guid? BranchId { get; private set; }

    public int Year { get; private set; }

    public int Month { get; private set; }

    public decimal Amount { get; set; }
}
