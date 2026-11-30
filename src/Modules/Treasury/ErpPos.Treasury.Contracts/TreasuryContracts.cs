namespace ErpPos.Treasury.Contracts;

public static class TreasuryApi
{
    public const string Accounts = "/api/v1/treasury/accounts";

    /// <summary>GET ?from=&amp;to= — the account's statement with running balance.</summary>
    public static string Statement(Guid accountId, DateOnly from, DateOnly to) =>
        $"/api/v1/treasury/accounts/{accountId}/statement?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";

    /// <summary>POST money in (not from a sale): owner's capital, a customer paying in cash, …</summary>
    public const string Receipts = "/api/v1/treasury/receipts";

    /// <summary>POST money out (not a purchase bill yet): rent, fuel, bank fees, …</summary>
    public const string Payments = "/api/v1/treasury/payments";

    public const string Transfers = "/api/v1/treasury/transfers";

    /// <summary>GET ?from=&amp;to=&amp;accountId= — recent movements of all accounts.</summary>
    public const string Movements = "/api/v1/treasury/movements";
}

public static class TreasuryPermissions
{
    public const string View = "treasury.view";
    public const string Manage = "treasury.manage";
}

/// <param name="Kind">0 cash (safe), 1 bank, 2 mobile money, 3 till drawer.</param>
public sealed record MoneyAccountDto(Guid Id, string Code, string Name, int Kind, Guid? BranchId, Guid? TillId, string? BankName, string? AccountNumber,
    string Currency, bool IsActive, string? Note, decimal Balance);

public sealed record SaveMoneyAccountRequest(string Code, string Name, int Kind, Guid? BranchId, string? BankName, string? AccountNumber, bool IsActive, string? Note);

/// <param name="Direction">0 in, 1 out.</param>
/// <param name="Kind">See the MoneyKind list: 1 POS sale, 2 refund, 3 void, 4 cash in, 5 drop, 6 expense, 7 receipt, 8 payment, 9 transfer, 10 over/short, 11 float.</param>
public sealed record MoneyMovementDto(Guid Id, Guid AccountId, string Account, DateOnly BusinessDate, DateTime PostedAtUtc, int Direction, int Kind,
    decimal Amount, decimal? Balance, string? Number, string? Reference, string? Counterparty, string? Category, string? Note, string SourceType,
    Guid SourceId, Guid? SessionId, Guid? PaymentMethodId);

public sealed record AccountStatementDto(MoneyAccountDto Account, DateOnly From, DateOnly To, decimal Opening, decimal In, decimal Out, decimal Closing,
    IReadOnlyList<MoneyMovementDto> Movements);

/// <summary>A receipt or a payment on one account.</summary>
public sealed record CreateMoneyEntryRequest(Guid AccountId, DateOnly? BusinessDate, decimal Amount, string? Counterparty, string? Category,
    string? Reference, string? Note);

public sealed record CreateTransferRequest(Guid FromAccountId, Guid ToAccountId, DateOnly? BusinessDate, decimal Amount, string? Reference, string? Note);

public sealed record TreasuryResult(bool Success, string? ErrorCode, string? ErrorMessage, Guid? Id = null, string? Number = null)
{
    public static TreasuryResult Ok(Guid id, string? number = null) => new(true, null, null, id, number);

    public static TreasuryResult Fail(string code, string message) => new(false, code, message);
}

// ---- cash sessions (POS shifts) ----------------------------------------------------------------

/// <param name="Status">0 open, 1 closed.</param>
public sealed record CashSessionDto(Guid Id, string Number, Guid AccountId, Guid BranchId, Guid? TillId, DateOnly BusinessDate, DateTime OpenedAtUtc,
    Guid? OpenedBy, decimal OpeningFloat, int Status, DateTime? ClosedAtUtc, Guid? ClosedBy, decimal ExpectedCash, decimal CountedCash, decimal Difference,
    string? Note);

/// <summary>The drawer during a shift: what came in and went out, and what should be in it now.</summary>
public sealed record CashSummaryDto(decimal OpeningFloat, decimal CashSales, decimal CashRefunds, decimal CashIn, decimal CashDrops, decimal Expenses,
    decimal Other, decimal Expected, IReadOnlyList<MoneyMovementDto> Movements);

/// <summary>One money line posted by another module (sale payment, refund).</summary>
/// <param name="Kind">MoneyKind value (1 POS sale, 2 refund, …).</param>
public sealed record MoneyLine(Guid AccountId, bool In, int Kind, decimal Amount, Guid? PaymentMethodId = null, string? Reference = null);

/// <summary>Money lines of one document, posted in the caller's transaction.</summary>
public sealed record MoneyPost(string SourceType, Guid SourceId, DateOnly BusinessDate, Guid? SessionId, string? Number, IReadOnlyList<MoneyLine> Lines);

/// <summary>Cash moves during a shift.</summary>
public enum CashMoveKind
{
    /// <summary>Money put into the drawer (change top-up), optionally taken from another account.</summary>
    CashIn = 4,

    /// <summary>Money taken out to the safe or the bank (optionally into that account).</summary>
    CashDrop = 5,

    /// <summary>A small expense paid from the drawer.</summary>
    Expense = 6,
}

/// <summary>
/// Treasury as the POS sees it: till shifts (cash sessions on the till's drawer), cash moves,
/// money lines of sales / refunds / voids, and the branch day close.
/// </summary>
public interface ITreasuryGateway
{
    /// <summary>The till's open shift, if any.</summary>
    Task<CashSessionDto?> OpenSessionAsync(Guid tillId, CancellationToken cancellationToken = default);

    Task<CashSessionDto?> SessionAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <param name="tillName">Used to name the drawer account the first time.</param>
    Task<TreasuryResult> StartSessionAsync(Guid tillId, Guid branchId, string tillName, decimal openingFloat, DateOnly businessDate,
        CancellationToken cancellationToken = default);

    /// <summary>What the till's drawer holds now (the float suggested when a shift opens).</summary>
    Task<decimal> DrawerBalanceAsync(Guid tillId, CancellationToken cancellationToken = default);

    Task<TreasuryResult> CashMoveAsync(Guid sessionId, CashMoveKind kind, decimal amount, Guid? otherAccountId, string? category, string? note,
        CancellationToken cancellationToken = default);

    Task<CashSummaryDto?> SummaryAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Closes the shift with the counted cash; a difference needs a note and is posted as over / short.</summary>
    Task<TreasuryResult> CloseSessionAsync(Guid sessionId, decimal countedCash, string? note, string? countDetail, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CashSessionDto>> SessionsAsync(Guid? branchId, DateOnly? businessDate, CancellationToken cancellationToken = default);

    /// <summary>Adds the movements to the caller's unit of work (it saves them with its own document).</summary>
    void Post(MoneyPost post);

    /// <summary>Adds the opposite of a document's movements (in the given session) to the caller's unit of work; false when it had none.</summary>
    Task<bool> ReverseAsync(string sourceType, Guid sourceId, DateOnly businessDate, Guid? sessionId, CancellationToken cancellationToken = default);

    Task<bool> HasMovementsAsync(string sourceType, Guid sourceId, CancellationToken cancellationToken = default);

    Task<bool> IsDayClosedAsync(Guid branchId, DateOnly businessDate, CancellationToken cancellationToken = default);

    /// <summary>Closes the branch day: refused while a shift of the branch is still open.</summary>
    Task<TreasuryResult> CloseDayAsync(Guid branchId, DateOnly businessDate, string? note, CancellationToken cancellationToken = default);

    Task<TreasuryResult> ReopenDayAsync(Guid branchId, DateOnly businessDate, CancellationToken cancellationToken = default);
}

/// <summary>Movement kinds as other modules send them (same values as the Treasury domain list).</summary>
public enum MoneyKindCode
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
    OverShort = 10,
    FloatAdjust = 11,
    SupplierPayment = 12,
    CustomerReceipt = 13,
}
