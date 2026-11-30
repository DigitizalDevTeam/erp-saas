using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Domain;
using ErpPos.Platform.Data;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Accounting.Infrastructure;

/// <summary>
/// Fiscal years and periods (PHASE-04 part 1): months open / soft-locked / closed (enforced on every
/// posting by the ledger writer), year-end closing (income and expense to retained earnings, every
/// period closed, next year created) and reopening (the closing journal reversed). Balance-sheet
/// accounts carry forward by themselves: balances are sums of the ledger from the beginning.
/// </summary>
public sealed class FiscalService(ErpPosDbContext db, IClock clock, ICurrentActor actor)
{
    public const string ClosingSource = "year_close";

    public async Task<IReadOnlyList<FiscalYearDto>> YearsAsync(CancellationToken ct = default)
    {
        var years = await db.Set<FiscalYear>().AsNoTracking().Where(y => !y.IsDeleted).OrderByDescending(y => y.StartDate).ToListAsync(ct).ConfigureAwait(false);
        var periods = (await db.Set<FiscalPeriod>().AsNoTracking().Where(p => !p.IsDeleted).ToListAsync(ct).ConfigureAwait(false)).ToLookup(p => p.FiscalYearId);
        var closingIds = years.Where(y => y.ClosingJournalId != null).Select(y => y.ClosingJournalId!.Value).ToList();
        var numbers = (await db.Set<Journal>().AsNoTracking().Where(j => closingIds.Contains(j.Id)).ToListAsync(ct).ConfigureAwait(false)).ToDictionary(j => j.Id, j => j.Number);
        return years.Select(y => new FiscalYearDto(y.Id, y.Name, y.StartDate, y.EndDate, (int)y.Status, y.ClosingJournalId,
            y.ClosingJournalId is { } j ? numbers.GetValueOrDefault(j) : null,
            periods[y.Id].OrderBy(p => p.Number).Select(p => new FiscalPeriodDto(p.Id, p.Number, p.StartDate, p.EndDate, (int)p.Status)).ToList())).ToList();
    }

    /// <summary>A year of twelve months from the given start; years can't overlap.</summary>
    public async Task<AccountingResult> CreateYearAsync(CreateFiscalYearRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var start = r.StartDate;
        var end = start.AddYears(1).AddDays(-1);
        if (await db.Set<FiscalYear>().AnyAsync(y => !y.IsDeleted && y.StartDate <= end && y.EndDate >= start, ct).ConfigureAwait(false))
        {
            return AccountingResult.Fail("fiscal.overlap", "This year overlaps another fiscal year.");
        }

        var year = new FiscalYear(string.IsNullOrWhiteSpace(r.Name) ? (start.Month == 1 ? $"{start.Year}" : $"{start.Year}/{end.Year}") : r.Name.Trim(), start, end);
        db.Add(year);
        for (var i = 0; i < 12; i++)
        {
            var from = start.AddMonths(i);
            db.Add(new FiscalPeriod(year.Id, i + 1, from, from.AddMonths(1).AddDays(-1)));
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(year.Id, year.Name);
    }

    /// <summary>Opens, soft-locks or closes one month (only while its year is open).</summary>
    public async Task<AccountingResult> SetPeriodAsync(Guid periodId, SetPeriodStatusRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (!Enum.IsDefined(typeof(PeriodStatus), r.Status))
        {
            return AccountingResult.Fail("fiscal.status", "Unknown period status.");
        }

        var period = await db.Set<FiscalPeriod>().FirstOrDefaultAsync(p => p.Id == periodId, ct).ConfigureAwait(false);
        if (period is null)
        {
            return AccountingResult.Fail("fiscal.not_found", "Period not found.");
        }

        var year = await db.Set<FiscalYear>().AsNoTracking().FirstAsync(y => y.Id == period.FiscalYearId, ct).ConfigureAwait(false);
        if (year.Status == FiscalYearStatus.Closed)
        {
            return AccountingResult.Fail("fiscal.year_closed", "The year is closed; reopen it first.");
        }

        period.Status = (PeriodStatus)r.Status;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(period.Id);
    }

    /// <summary>
    /// Closes a year: one closing journal on its last day takes every income and expense account to
    /// zero against retained earnings; all its periods close; the next year is created if missing.
    /// </summary>
    public async Task<AccountingResult> CloseYearAsync(Guid yearId, CancellationToken ct = default)
    {
        var year = await db.Set<FiscalYear>().FirstOrDefaultAsync(y => y.Id == yearId, ct).ConfigureAwait(false);
        if (year is null || year.Status == FiscalYearStatus.Closed)
        {
            return AccountingResult.Fail("fiscal.not_open", "Year not found or already closed.");
        }

        if (await db.Set<FiscalYear>().AnyAsync(y => y.EndDate < year.StartDate && y.Status == FiscalYearStatus.Open && !y.IsDeleted, ct).ConfigureAwait(false))
        {
            return AccountingResult.Fail("fiscal.earlier_open", "Close the earlier year first.");
        }

        var resolver = await MappingResolver.LoadAsync(db, ct).ConfigureAwait(false);
        var retained = resolver.Resolve(MappingKeys.ClosingRetainedEarnings);
        var results = resolver.Accounts.Values.Where(a => a.Class is AccountClass.Income or AccountClass.Expense).Select(a => a.Id).ToList();
        var balances = await db.Set<JournalLine>().AsNoTracking()
            .Where(l => l.Date >= year.StartDate && l.Date <= year.EndDate && results.Contains(l.AccountId))
            .GroupBy(l => new { l.AccountId, l.BranchId })
            .Select(g => new { g.Key.AccountId, g.Key.BranchId, Balance = g.Sum(l => l.Debit - l.Credit) })
            .ToListAsync(ct).ConfigureAwait(false);

        var draft = new JournalDraft(JournalKind.Closing, year.EndDate, $"Year-end closing {year.Name}", ClosingSource, year.Id) { Reference = year.Name };
        foreach (var b in balances.Where(b => b.Balance != 0))
        {
            draft.Add(new DraftLine(b.AccountId, -b.Balance) { BranchId = b.BranchId, Description = "Closing" });
            draft.Add(new DraftLine(retained, b.Balance) { BranchId = b.BranchId, Description = "Result of the year" });
        }

        // Retained earnings lines per branch are summed into one per branch.
        var merged = draft.Lines.Where(l => l.AccountId == retained).GroupBy(l => l.BranchId).Select(g => new DraftLine(retained, g.Sum(l => l.Amount))
        {
            BranchId = g.Key, Description = "Result of the year",
        }).ToList();
        draft.Lines.RemoveAll(l => l.AccountId == retained);
        foreach (var m in merged)
        {
            draft.Add(m);
        }

        var written = await LedgerWriter.AddAsync(db, [draft], resolver.Accounts, clock.UtcNow.UtcDateTime, actor.UserId, ct, PostingGate.IgnoreLocks).ConfigureAwait(false);
        (year.Status, year.ClosingJournalId, year.ClosedAtUtc, year.ClosedBy) = (FiscalYearStatus.Closed, (written.Count > 0 ? written[0].Id : (Guid?)null), clock.UtcNow.UtcDateTime, actor.UserId);
        foreach (var p in await db.Set<FiscalPeriod>().Where(p => p.FiscalYearId == year.Id).ToListAsync(ct).ConfigureAwait(false))
        {
            p.Status = PeriodStatus.Closed;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var nextStart = year.EndDate.AddDays(1);
        if (!await db.Set<FiscalYear>().AnyAsync(y => y.StartDate == nextStart && !y.IsDeleted, ct).ConfigureAwait(false))
        {
            await CreateYearAsync(new CreateFiscalYearRequest(nextStart), ct).ConfigureAwait(false);
        }

        return AccountingResult.Ok(year.Id, (written.Count > 0 ? written[0].Number : null));
    }

    /// <summary>Reopens the last closed year: its closing journal is reversed and its periods become soft-locked.</summary>
    public async Task<AccountingResult> ReopenYearAsync(Guid yearId, CancellationToken ct = default)
    {
        var year = await db.Set<FiscalYear>().FirstOrDefaultAsync(y => y.Id == yearId, ct).ConfigureAwait(false);
        if (year is not { Status: FiscalYearStatus.Closed })
        {
            return AccountingResult.Fail("fiscal.not_closed", "Year not found or not closed.");
        }

        if (await db.Set<FiscalYear>().AnyAsync(y => y.StartDate > year.EndDate && y.Status == FiscalYearStatus.Closed && !y.IsDeleted, ct).ConfigureAwait(false))
        {
            return AccountingResult.Fail("fiscal.later_closed", "A later year is closed; reopen that first.");
        }

        if (year.ClosingJournalId is { } closingId)
        {
            var closing = await db.Set<Journal>().FirstAsync(j => j.Id == closingId, ct).ConfigureAwait(false);
            var lines = await db.Set<JournalLine>().AsNoTracking().Where(l => l.JournalId == closingId).ToListAsync(ct).ConfigureAwait(false);
            var draft = new JournalDraft(JournalKind.Closing, year.EndDate, $"Year reopened {year.Name}", ClosingSource, year.Id) { Reference = year.Name, ReversalOfId = closingId };
            foreach (var l in lines)
            {
                draft.Add(new DraftLine(l.AccountId, l.Credit - l.Debit) { BranchId = l.BranchId, Description = l.Description });
            }

            var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, ct).ConfigureAwait(false);
            var written = await LedgerWriter.AddAsync(db, [draft], accounts, clock.UtcNow.UtcDateTime, actor.UserId, ct, PostingGate.IgnoreLocks).ConfigureAwait(false);
            (closing.Status, closing.ReversedById) = (JournalStatus.Reversed, (written.Count > 0 ? written[0].Id : (Guid?)null));
        }

        (year.Status, year.ClosingJournalId, year.ClosedAtUtc, year.ClosedBy) = (FiscalYearStatus.Open, null, null, null);
        foreach (var p in await db.Set<FiscalPeriod>().Where(p => p.FiscalYearId == year.Id).ToListAsync(ct).ConfigureAwait(false))
        {
            p.Status = PeriodStatus.SoftLocked;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(year.Id);
    }
}
