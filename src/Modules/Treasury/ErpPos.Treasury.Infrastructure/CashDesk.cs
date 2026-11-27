using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Contracts;
using ErpPos.Treasury.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Treasury.Infrastructure;

/// <summary>
/// Till shifts as treasury cash sessions (PLAN decision 12), cash moves, the money lines of POS
/// documents, and the branch day close. erp-saas rules (one open shift per till, a difference at
/// close needs a reason, the closed day blocks sales) with the plan's fixes: the drawer is a real
/// account, so its balance always equals what the last close counted.
/// </summary>
public sealed class CashDesk(ErpPosDbContext db, IDocumentNumbering numbering, IClock clock, ICurrentActor actor) : ITreasuryGateway
{
    public const string SessionSource = "cash_session";

    public async Task<CashSessionDto?> OpenSessionAsync(Guid tillId, CancellationToken cancellationToken = default) =>
        await db.Set<CashSession>().AsNoTracking().Where(s => s.TillId == tillId && s.Status == CashSessionStatus.Open && !s.IsDeleted)
            .OrderByDescending(s => s.OpenedAtUtc).Select(s => Dto(s)).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public async Task<CashSessionDto?> SessionAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        await db.Set<CashSession>().AsNoTracking().Where(s => s.Id == sessionId).Select(s => Dto(s)).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<CashSessionDto>> SessionsAsync(Guid? branchId, DateOnly? businessDate, CancellationToken cancellationToken = default) =>
        await db.Set<CashSession>().AsNoTracking()
            .Where(s => !s.IsDeleted && (branchId == null || s.BranchId == branchId) && (businessDate == null || s.BusinessDate == businessDate))
            .OrderByDescending(s => s.OpenedAtUtc).Take(200).Select(s => Dto(s)).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<decimal> DrawerBalanceAsync(Guid tillId, CancellationToken cancellationToken = default)
    {
        var drawer = await db.Set<MoneyAccount>().AsNoTracking().Where(a => a.TillId == tillId && a.Kind == MoneyAccountKind.Drawer)
            .Select(a => (Guid?)a.Id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return drawer is { } id ? await BalanceAsync(id, cancellationToken).ConfigureAwait(false) : 0;
    }

    public async Task<TreasuryResult> StartSessionAsync(Guid tillId, Guid branchId, string tillName, decimal openingFloat, DateOnly businessDate,
        CancellationToken cancellationToken = default)
    {
        if (openingFloat < 0)
        {
            return TreasuryResult.Fail("shift.float", "The opening float can't be negative.");
        }

        if (await OpenSessionAsync(tillId, cancellationToken).ConfigureAwait(false) is { } open)
        {
            return TreasuryResult.Fail("shift.already_open", $"Shift {open.Number} is already open on this till; join it.");
        }

        if (await IsDayClosedAsync(branchId, businessDate, cancellationToken).ConfigureAwait(false))
        {
            return TreasuryResult.Fail("shift.day_closed", "The day is closed for this branch.");
        }

        var drawer = await db.Set<MoneyAccount>().FirstOrDefaultAsync(a => a.TillId == tillId && a.Kind == MoneyAccountKind.Drawer, cancellationToken).ConfigureAwait(false);
        if (drawer is null)
        {
            var count = await db.Set<MoneyAccount>().CountAsync(a => a.Kind == MoneyAccountKind.Drawer, cancellationToken).ConfigureAwait(false);
            drawer = new MoneyAccount($"GAV{count + 1:00}", $"Gaveta {tillName}", MoneyAccountKind.Drawer) { TillId = tillId, BranchId = branchId };
            db.Add(drawer);
        }

        var now = clock.UtcNow.UtcDateTime;
        var session = new CashSession(drawer.Id, branchId, tillId, businessDate, now, actor.UserId, openingFloat)
        {
            Number = await numbering.NextAsync("pos_shift", businessDate, tillId, cancellationToken).ConfigureAwait(false),
        };
        db.Add(session);

        // The drawer holds what the last close counted; a different float is recorded, never hidden.
        var held = await BalanceAsync(drawer.Id, cancellationToken).ConfigureAwait(false);
        if (openingFloat != held)
        {
            db.Add(new MoneyMovement(drawer.Id, businessDate, now, openingFloat > held ? MoneyDirection.In : MoneyDirection.Out, MoneyKind.FloatAdjust,
                Math.Abs(openingFloat - held), SessionSource, session.Id)
            { SessionId = session.Id, Number = session.Number, UserId = actor.UserId, Note = "Opening float" });
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return TreasuryResult.Ok(session.Id, session.Number);
    }

    public async Task<TreasuryResult> CashMoveAsync(Guid sessionId, CashMoveKind kind, decimal amount, Guid? otherAccountId, string? category, string? note,
        CancellationToken cancellationToken = default)
    {
        var session = await db.Set<CashSession>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == sessionId, cancellationToken).ConfigureAwait(false);
        if (session is not { Status: CashSessionStatus.Open })
        {
            return TreasuryResult.Fail("shift.not_open", "The shift isn't open.");
        }

        if (amount <= 0 || !Enum.IsDefined(kind))
        {
            return TreasuryResult.Fail("cash.amount", "Enter an amount above zero.");
        }

        if (kind == CashMoveKind.Expense && string.IsNullOrWhiteSpace(note) && string.IsNullOrWhiteSpace(category))
        {
            return TreasuryResult.Fail("cash.reason", "Say what the expense was for.");
        }

        var expected = (await SummaryAsync(sessionId, cancellationToken).ConfigureAwait(false))!.Expected;
        if (kind != CashMoveKind.CashIn && amount > expected)
        {
            return TreasuryResult.Fail("cash.not_enough", $"The drawer should only hold {expected:N2}.");
        }

        MoneyAccount? other = null;
        if (otherAccountId is { } oid)
        {
            other = await db.Set<MoneyAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == oid && a.IsActive && !a.IsDeleted, cancellationToken).ConfigureAwait(false);
            if (other is null || other.Id == session.AccountId || kind == CashMoveKind.Expense)
            {
                return TreasuryResult.Fail("cash.account", "Choose another active money account (not for expenses).");
            }
        }

        var now = clock.UtcNow.UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        var id = Ids.New();
        var into = kind == CashMoveKind.CashIn;
        db.Add(new MoneyMovement(session.AccountId, today, now, into ? MoneyDirection.In : MoneyDirection.Out, (MoneyKind)kind, amount, SessionSource, session.Id)
        {
            SessionId = session.Id,
            Number = session.Number,
            Category = Clean(category, 60),
            Note = Clean(note, 500),
            UserId = actor.UserId,
            TransferId = other is null ? null : id,
        });
        if (other is not null)
        {
            db.Add(new MoneyMovement(other.Id, today, now, into ? MoneyDirection.Out : MoneyDirection.In, (MoneyKind)kind, amount, SessionSource, session.Id)
            {
                Number = session.Number,
                Note = Clean(note, 500),
                UserId = actor.UserId,
                TransferId = id,
            });
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return TreasuryResult.Ok(session.Id, session.Number);
    }

    public async Task<CashSummaryDto?> SummaryAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var session = await db.Set<CashSession>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == sessionId, cancellationToken).ConfigureAwait(false);
        if (session is null)
        {
            return null;
        }

        var account = await db.Set<MoneyAccount>().AsNoTracking().Where(a => a.Id == session.AccountId).Select(a => a.Name).FirstAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.Set<MoneyMovement>().AsNoTracking().Where(m => m.SessionId == sessionId && m.AccountId == session.AccountId)
            .OrderBy(m => m.PostedAtUtc).ToListAsync(cancellationToken).ConfigureAwait(false);
        decimal Sum(params MoneyKind[] kinds) => rows.Where(m => kinds.Contains(m.Kind)).Sum(m => m.SignedAmount);
        var sales = Sum(MoneyKind.PosSale);
        var refunds = -Sum(MoneyKind.PosRefund, MoneyKind.PosVoid);
        var cashIn = Sum(MoneyKind.CashIn);
        var drops = -Sum(MoneyKind.CashDrop);
        var expenses = -Sum(MoneyKind.Expense);
        var floatAdjust = Sum(MoneyKind.FloatAdjust);
        var overShort = Sum(MoneyKind.OverShort);
        var other = rows.Sum(m => m.SignedAmount) - sales + refunds - cashIn + drops + expenses - floatAdjust - overShort;
        var expected = session.OpeningFloat + sales - refunds + cashIn - drops - expenses + other;
        var running = session.OpeningFloat;
        var list = rows.Where(m => m.Kind is not (MoneyKind.FloatAdjust or MoneyKind.OverShort)).Select(m =>
        {
            running += m.SignedAmount;
            return Dto(m, account, running);
        }).ToList();
        return new CashSummaryDto(session.OpeningFloat, sales, refunds, cashIn, drops, expenses, other, expected, list);
    }

    public async Task<TreasuryResult> CloseSessionAsync(Guid sessionId, decimal countedCash, string? note, string? countDetail, CancellationToken cancellationToken = default)
    {
        var session = await db.Set<CashSession>().FirstOrDefaultAsync(s => s.Id == sessionId, cancellationToken).ConfigureAwait(false);
        if (session is null)
        {
            return TreasuryResult.Fail("shift.not_found", "Shift not found.");
        }

        if (session.Status == CashSessionStatus.Closed)
        {
            return TreasuryResult.Ok(session.Id, session.Number); // closed twice (double click, retry): same answer
        }

        if (countedCash < 0)
        {
            return TreasuryResult.Fail("shift.count", "The counted cash can't be negative.");
        }

        var expected = (await SummaryAsync(sessionId, cancellationToken).ConfigureAwait(false))!.Expected;
        var difference = countedCash - expected;
        if (difference != 0 && string.IsNullOrWhiteSpace(note))
        {
            return TreasuryResult.Fail("shift.reason", $"The count differs by {difference:N2}: say why.");
        }

        var now = clock.UtcNow.UtcDateTime;
        if (difference != 0)
        {
            db.Add(new MoneyMovement(session.AccountId, DateOnly.FromDateTime(now), now, difference > 0 ? MoneyDirection.In : MoneyDirection.Out,
                MoneyKind.OverShort, Math.Abs(difference), SessionSource, session.Id)
            { SessionId = session.Id, Number = session.Number, UserId = actor.UserId, Note = Clean(note, 500) });
        }

        (session.Status, session.ClosedAtUtc, session.ClosedBy, session.ExpectedCash, session.CountedCash, session.Difference, session.Note, session.CountDetail) =
            (CashSessionStatus.Closed, now, actor.UserId, expected, countedCash, difference, Clean(note, 500), Clean(countDetail, 300));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return TreasuryResult.Ok(session.Id, session.Number);
    }

    public void Post(MoneyPost post)
    {
        ArgumentNullException.ThrowIfNull(post);
        var now = clock.UtcNow.UtcDateTime;
        foreach (var l in post.Lines.Where(l => l.Amount != 0))
        {
            db.Add(new MoneyMovement(l.AccountId, post.BusinessDate, now, l.In == l.Amount > 0 ? MoneyDirection.In : MoneyDirection.Out, (MoneyKind)l.Kind,
                Math.Abs(l.Amount), post.SourceType, post.SourceId)
            { SessionId = post.SessionId, Number = post.Number, PaymentMethodId = l.PaymentMethodId, Reference = Clean(l.Reference, 100), UserId = actor.UserId });
        }
    }

    public async Task<bool> ReverseAsync(string sourceType, Guid sourceId, DateOnly businessDate, Guid? sessionId, CancellationToken cancellationToken = default)
    {
        var rows = await db.Set<MoneyMovement>().AsNoTracking().Where(m => m.SourceType == sourceType && m.SourceId == sourceId && m.ReversalOfId == null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return false;
        }

        var drawer = sessionId is { } sid
            ? await db.Set<CashSession>().AsNoTracking().Where(s => s.Id == sid).Select(s => (Guid?)s.AccountId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : null;
        var now = clock.UtcNow.UtcDateTime;
        var drawers = await db.Set<MoneyAccount>().AsNoTracking().Where(a => a.Kind == MoneyAccountKind.Drawer).Select(a => a.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var m in rows)
        {
            // Cash goes back out of the drawer that is open now; other accounts (card, mobile) are reversed where they were.
            var account = drawers.Contains(m.AccountId) && drawer is { } d ? d : m.AccountId;
            db.Add(new MoneyMovement(account, businessDate, now, m.Direction == MoneyDirection.In ? MoneyDirection.Out : MoneyDirection.In, MoneyKind.PosVoid,
                m.Amount, sourceType, sourceId)
            {
                SessionId = drawers.Contains(m.AccountId) ? sessionId : m.SessionId,
                Number = m.Number,
                PaymentMethodId = m.PaymentMethodId,
                ReversalOfId = m.Id,
                UserId = actor.UserId,
            });
        }

        return true;
    }

    public Task<bool> HasMovementsAsync(string sourceType, Guid sourceId, CancellationToken cancellationToken = default) =>
        db.Set<MoneyMovement>().AnyAsync(m => m.SourceType == sourceType && m.SourceId == sourceId, cancellationToken);

    public Task<bool> IsDayClosedAsync(Guid branchId, DateOnly businessDate, CancellationToken cancellationToken = default) =>
        db.Set<DayClose>().AnyAsync(d => d.BranchId == branchId && d.BusinessDate == businessDate && d.ReopenedAtUtc == null && !d.IsDeleted, cancellationToken);

    public async Task<TreasuryResult> CloseDayAsync(Guid branchId, DateOnly businessDate, string? note, CancellationToken cancellationToken = default)
    {
        if (await IsDayClosedAsync(branchId, businessDate, cancellationToken).ConfigureAwait(false))
        {
            return TreasuryResult.Fail("day.closed", "This day is already closed.");
        }

        var sessions = await db.Set<CashSession>().AsNoTracking().Where(s => s.BranchId == branchId && !s.IsDeleted
            && (s.BusinessDate == businessDate || s.Status == CashSessionStatus.Open)).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (sessions.Any(s => s.Status == CashSessionStatus.Open))
        {
            // erp-saas closed them silently with "expected = counted"; here every drawer is counted first.
            return TreasuryResult.Fail("day.open_shifts", $"Close the open shifts first: {string.Join(", ", sessions.Where(s => s.Status == CashSessionStatus.Open).Select(s => s.Number))}.");
        }

        var day = new DayClose(branchId, businessDate, clock.UtcNow.UtcDateTime, actor.UserId)
        {
            SessionCount = sessions.Count,
            ExpectedCash = sessions.Sum(s => s.ExpectedCash),
            CountedCash = sessions.Sum(s => s.CountedCash),
            Difference = sessions.Sum(s => s.Difference),
            Note = Clean(note, 500),
        };
        db.Add(day);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return TreasuryResult.Ok(day.Id);
    }

    public async Task<TreasuryResult> ReopenDayAsync(Guid branchId, DateOnly businessDate, CancellationToken cancellationToken = default)
    {
        var day = await db.Set<DayClose>().FirstOrDefaultAsync(d => d.BranchId == branchId && d.BusinessDate == businessDate && d.ReopenedAtUtc == null && !d.IsDeleted,
            cancellationToken).ConfigureAwait(false);
        if (day is null)
        {
            return TreasuryResult.Fail("day.not_closed", "This day isn't closed.");
        }

        (day.ReopenedAtUtc, day.ReopenedBy) = (clock.UtcNow.UtcDateTime, actor.UserId);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return TreasuryResult.Ok(day.Id);
    }

    internal async Task<decimal> BalanceAsync(Guid accountId, CancellationToken ct)
    {
        var rows = await db.Set<MoneyMovement>().AsNoTracking().Where(m => m.AccountId == accountId)
            .GroupBy(m => m.Direction).Select(g => new { g.Key, Sum = g.Sum(m => m.Amount) }).ToListAsync(ct).ConfigureAwait(false);
        return rows.Where(r => r.Key == MoneyDirection.In).Sum(r => r.Sum) - rows.Where(r => r.Key == MoneyDirection.Out).Sum(r => r.Sum);
    }

    internal static MoneyMovementDto Dto(MoneyMovement m, string account, decimal? balance) =>
        new(m.Id, m.AccountId, account, m.BusinessDate, m.PostedAtUtc, (int)m.Direction, (int)m.Kind, m.Amount, balance, m.Number, m.Reference, m.Counterparty,
            m.Category, m.Note, m.SourceType, m.SourceId, m.SessionId, m.PaymentMethodId);

    private static CashSessionDto Dto(CashSession s) =>
        new(s.Id, s.Number, s.AccountId, s.BranchId, s.TillId, s.BusinessDate, s.OpenedAtUtc, s.OpenedBy, s.OpeningFloat, (int)s.Status, s.ClosedAtUtc, s.ClosedBy,
            s.ExpectedCash, s.CountedCash, s.Difference, s.Note);

    internal static string? Clean(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().Length > max ? value.Trim()[..max] : value.Trim();
}
