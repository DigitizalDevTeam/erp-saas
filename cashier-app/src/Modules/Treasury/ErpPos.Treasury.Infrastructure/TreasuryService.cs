using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Contracts;
using ErpPos.Treasury.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Treasury.Infrastructure;

/// <summary>Treasury core for the back office (Phase 2): money accounts, receipts, payments, transfers and statements.</summary>
public sealed class TreasuryService(ErpPosDbContext db, IDocumentNumbering numbering, IClock clock, ICurrentActor actor)
{
    public const string ReceiptSource = "cash_receipt";
    public const string PaymentSource = "cash_payment";
    public const string TransferSource = "cash_transfer";

    public async Task<IReadOnlyList<MoneyAccountDto>> AccountsAsync(bool includeInactive, CancellationToken ct = default)
    {
        var accounts = await db.Set<MoneyAccount>().AsNoTracking().Where(a => !a.IsDeleted && (includeInactive || a.IsActive))
            .OrderBy(a => a.Kind).ThenBy(a => a.Code).ToListAsync(ct).ConfigureAwait(false);
        var balances = await db.Set<MoneyMovement>().AsNoTracking().GroupBy(m => new { m.AccountId, m.Direction })
            .Select(g => new { g.Key.AccountId, g.Key.Direction, Sum = g.Sum(m => m.Amount) }).ToListAsync(ct).ConfigureAwait(false);
        return accounts.Select(a => Dto(a, balances.Where(b => b.AccountId == a.Id).Sum(b => b.Direction == MoneyDirection.In ? b.Sum : -b.Sum))).ToList();
    }

    public async Task<TreasuryResult> SaveAccountAsync(Guid? id, SaveMoneyAccountRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Code) || string.IsNullOrWhiteSpace(r.Name) || !Enum.IsDefined(typeof(MoneyAccountKind), r.Kind))
        {
            return TreasuryResult.Fail("account.invalid", "Enter a code, a name and the kind.");
        }

        var code = r.Code.Trim().ToUpperInvariant();
        if (await db.Set<MoneyAccount>().AnyAsync(a => a.Code == code && a.Id != id, ct).ConfigureAwait(false))
        {
            return TreasuryResult.Fail("account.code", "Another account has this code.");
        }

        var account = id is { } existing ? await db.Set<MoneyAccount>().FirstOrDefaultAsync(a => a.Id == existing, ct).ConfigureAwait(false) : null;
        if (id is not null && account is null)
        {
            return TreasuryResult.Fail("account.not_found", "Account not found.");
        }

        if (account is null)
        {
            if (r.Kind == (int)MoneyAccountKind.Drawer)
            {
                return TreasuryResult.Fail("account.drawer", "Till drawers are made when the till opens its first shift.");
            }

            account = new MoneyAccount(code, r.Name.Trim(), (MoneyAccountKind)r.Kind);
            db.Add(account);
        }
        else if (account.Kind != MoneyAccountKind.Drawer)
        {
            account.Kind = r.Kind == (int)MoneyAccountKind.Drawer ? account.Kind : (MoneyAccountKind)r.Kind;
        }

        (account.Code, account.Name, account.BranchId, account.BankName, account.AccountNumber, account.IsActive, account.Note) =
            (code, r.Name.Trim(), account.Kind == MoneyAccountKind.Drawer ? account.BranchId : r.BranchId, CashDesk.Clean(r.BankName, 100),
                CashDesk.Clean(r.AccountNumber, 60), r.IsActive, CashDesk.Clean(r.Note, 500));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TreasuryResult.Ok(account.Id);
    }

    /// <summary>Money in (receipt) or out (payment) on one account, numbered RT / PT.</summary>
    public async Task<TreasuryResult> EntryAsync(bool receipt, CreateMoneyEntryRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var account = await ActiveAsync(r.AccountId, ct).ConfigureAwait(false);
        if (account is null || r.Amount <= 0)
        {
            return TreasuryResult.Fail("entry.invalid", "Choose an active account and an amount above zero.");
        }

        if (account.Kind == MoneyAccountKind.Drawer)
        {
            return TreasuryResult.Fail("entry.drawer", "Use cash in / drop / expense on the POS for a till drawer.");
        }

        if (string.IsNullOrWhiteSpace(r.Counterparty) && string.IsNullOrWhiteSpace(r.Category))
        {
            return TreasuryResult.Fail("entry.who", "Say who paid / was paid, or the category.");
        }

        var date = r.BusinessDate ?? Today;
        if (!receipt && r.Amount > await BalanceOnAsync(account.Id, ct).ConfigureAwait(false) && account.Kind == MoneyAccountKind.Cash)
        {
            return TreasuryResult.Fail("entry.not_enough", "The cash account doesn't hold that much.");
        }

        var id = Ids.New();
        var number = await numbering.NextAsync(receipt ? ReceiptSource : PaymentSource, date, null, ct).ConfigureAwait(false);
        db.Add(new MoneyMovement(account.Id, date, clock.UtcNow.UtcDateTime, receipt ? MoneyDirection.In : MoneyDirection.Out,
            receipt ? MoneyKind.Receipt : MoneyKind.Payment, r.Amount, receipt ? ReceiptSource : PaymentSource, id)
        {
            Number = number,
            Counterparty = CashDesk.Clean(r.Counterparty, 150),
            Category = CashDesk.Clean(r.Category, 60),
            Reference = CashDesk.Clean(r.Reference, 100),
            Note = CashDesk.Clean(r.Note, 500),
            CostCentreId = r.CostCentreId,
            UserId = actor.UserId,
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TreasuryResult.Ok(id, number);
    }

    public async Task<TreasuryResult> TransferAsync(CreateTransferRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var from = await ActiveAsync(r.FromAccountId, ct).ConfigureAwait(false);
        var to = await ActiveAsync(r.ToAccountId, ct).ConfigureAwait(false);
        if (from is null || to is null || from.Id == to.Id || r.Amount <= 0)
        {
            return TreasuryResult.Fail("transfer.invalid", "Choose two different active accounts and an amount above zero.");
        }

        if (from.Kind == MoneyAccountKind.Drawer || to.Kind == MoneyAccountKind.Drawer)
        {
            return TreasuryResult.Fail("transfer.drawer", "Use cash in / drop on the POS for a till drawer.");
        }

        if (from.Kind == MoneyAccountKind.Cash && r.Amount > await BalanceOnAsync(from.Id, ct).ConfigureAwait(false))
        {
            return TreasuryResult.Fail("transfer.not_enough", "The cash account doesn't hold that much.");
        }

        var date = r.BusinessDate ?? Today;
        var id = Ids.New();
        var number = await numbering.NextAsync(TransferSource, date, null, ct).ConfigureAwait(false);
        var now = clock.UtcNow.UtcDateTime;
        foreach (var (account, direction) in new[] { (from, MoneyDirection.Out), (to, MoneyDirection.In) })
        {
            db.Add(new MoneyMovement(account.Id, date, now, direction, MoneyKind.Transfer, r.Amount, TransferSource, id)
            {
                Number = number,
                TransferId = id,
                Counterparty = direction == MoneyDirection.Out ? to.Name : from.Name,
                Reference = CashDesk.Clean(r.Reference, 100),
                Note = CashDesk.Clean(r.Note, 500),
                UserId = actor.UserId,
            });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TreasuryResult.Ok(id, number);
    }

    public async Task<AccountStatementDto?> StatementAsync(Guid accountId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var account = await db.Set<MoneyAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, ct).ConfigureAwait(false);
        if (account is null)
        {
            return null;
        }

        var before = await db.Set<MoneyMovement>().AsNoTracking().Where(m => m.AccountId == accountId && m.BusinessDate < from)
            .GroupBy(m => m.Direction).Select(g => new { g.Key, Sum = g.Sum(m => m.Amount) }).ToListAsync(ct).ConfigureAwait(false);
        var opening = before.Sum(b => b.Key == MoneyDirection.In ? b.Sum : -b.Sum);
        var rows = await db.Set<MoneyMovement>().AsNoTracking().Where(m => m.AccountId == accountId && m.BusinessDate >= from && m.BusinessDate <= to)
            .OrderBy(m => m.BusinessDate).ThenBy(m => m.PostedAtUtc).ToListAsync(ct).ConfigureAwait(false);
        var running = opening;
        var list = rows.Select(m =>
        {
            running += m.SignedAmount;
            return CashDesk.Dto(m, account.Name, running);
        }).ToList();
        var inSum = rows.Where(m => m.Direction == MoneyDirection.In).Sum(m => m.Amount);
        var outSum = rows.Where(m => m.Direction == MoneyDirection.Out).Sum(m => m.Amount);
        return new AccountStatementDto(Dto(account, await BalanceOnAsync(account.Id, ct).ConfigureAwait(false)), from, to, opening, inSum, outSum, opening + inSum - outSum, list);
    }

    public async Task<IReadOnlyList<MoneyMovementDto>> MovementsAsync(DateOnly from, DateOnly to, Guid? accountId, CancellationToken ct = default)
    {
        var names = await db.Set<MoneyAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name, ct).ConfigureAwait(false);
        var rows = await db.Set<MoneyMovement>().AsNoTracking()
            .Where(m => m.BusinessDate >= from && m.BusinessDate <= to && (accountId == null || m.AccountId == accountId))
            .OrderByDescending(m => m.PostedAtUtc).Take(500).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(m => CashDesk.Dto(m, names.GetValueOrDefault(m.AccountId) ?? "?", null)).ToList();
    }

    private DateOnly Today => DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

    private Task<MoneyAccount?> ActiveAsync(Guid id, CancellationToken ct) =>
        db.Set<MoneyAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.IsActive && !a.IsDeleted, ct);

    private async Task<decimal> BalanceOnAsync(Guid accountId, CancellationToken ct)
    {
        var rows = await db.Set<MoneyMovement>().AsNoTracking().Where(m => m.AccountId == accountId)
            .GroupBy(m => m.Direction).Select(g => new { g.Key, Sum = g.Sum(m => m.Amount) }).ToListAsync(ct).ConfigureAwait(false);
        return rows.Sum(r => r.Key == MoneyDirection.In ? r.Sum : -r.Sum);
    }

    private static MoneyAccountDto Dto(MoneyAccount a, decimal balance) =>
        new(a.Id, a.Code, a.Name, (int)a.Kind, a.BranchId, a.TillId, a.BankName, a.AccountNumber, a.Currency, a.IsActive, a.Note, balance);
}
