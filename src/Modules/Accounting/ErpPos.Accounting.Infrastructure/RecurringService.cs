using System.Globalization;
using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Domain;
using ErpPos.Platform.Data;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Accounting.Infrastructure;

/// <summary>
/// Recurring journals, journal import from CSV (with the duplicate report, as in erp-saas) and
/// budgets (PHASE-04 part 3b). Recurring and imported journals go through the same rules as manual
/// journals (balanced, no control accounts, period locks).
/// </summary>
public sealed class RecurringService(ErpPosDbContext db, AccountingService accounting, IClock clock)
{
    public const string RecurringSource = "manual";

    private DateOnly Today => DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

    // ---- recurring ---------------------------------------------------------------------------

    public async Task<IReadOnlyList<RecurringJournalDto>> TemplatesAsync(CancellationToken ct = default)
    {
        var templates = await db.Set<RecurringJournal>().AsNoTracking().Where(t => !t.IsDeleted).OrderBy(t => t.NextDate).ToListAsync(ct).ConfigureAwait(false);
        var lines = (await db.Set<RecurringJournalLine>().AsNoTracking().ToListAsync(ct).ConfigureAwait(false)).ToLookup(l => l.RecurringJournalId);
        return templates.Select(t => new RecurringJournalDto(t.Id, t.Description, t.Reference, (int)t.Frequency, t.NextDate, t.EndDate, t.IsActive,
            lines[t.Id].Sum(l => l.Debit), lines[t.Id].OrderBy(l => l.LineNo).Select(l => new ManualJournalLine(l.AccountId, l.Debit, l.Credit, l.Description, null)).ToList()))
            .ToList();
    }

    public async Task<AccountingResult> SaveTemplateAsync(Guid? id, SaveRecurringJournalRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Description) || r.Lines is null || r.Lines.Count < 2 || !Enum.IsDefined(typeof(RecurrenceFrequency), r.Frequency))
        {
            return AccountingResult.Fail("journal.invalid", "Enter a description and at least two lines.");
        }

        if (r.Lines.Sum(l => l.Debit) != r.Lines.Sum(l => l.Credit) || r.Lines.Any(l => l.Debit < 0 || l.Credit < 0 || (l.Debit != 0 && l.Credit != 0)))
        {
            return AccountingResult.Fail("journal.unbalanced", "Debits and credits must be equal, one per line.");
        }

        var template = id is { } existing ? await db.Set<RecurringJournal>().FirstOrDefaultAsync(t => t.Id == existing, ct).ConfigureAwait(false) : null;
        if (template is null)
        {
            template = new RecurringJournal(r.Description.Trim(), (RecurrenceFrequency)r.Frequency, r.NextDate);
            db.Add(template);
        }
        else
        {
            db.RemoveRange(await db.Set<RecurringJournalLine>().Where(l => l.RecurringJournalId == template.Id).ToListAsync(ct).ConfigureAwait(false));
        }

        (template.Description, template.Reference, template.Frequency, template.NextDate, template.EndDate, template.BranchId, template.IsActive) =
            (r.Description.Trim(), string.IsNullOrWhiteSpace(r.Reference) ? null : r.Reference.Trim(), (RecurrenceFrequency)r.Frequency, r.NextDate, r.EndDate, r.BranchId,
                r.IsActive);
        var no = 0;
        foreach (var l in r.Lines.Where(l => l.Debit != 0 || l.Credit != 0))
        {
            db.Add(new RecurringJournalLine(template.Id, ++no, l.AccountId, l.Debit, l.Credit) { Description = l.Description });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(template.Id);
    }

    /// <summary>Posts every due journal (catching up missed months); a template whose journal is refused stays due and is reported.</summary>
    public async Task<JournalImportReport> RunDueAsync(CancellationToken ct = default)
    {
        var today = Today;
        var due = await db.Set<RecurringJournal>().Where(t => t.IsActive && !t.IsDeleted && t.NextDate <= today).ToListAsync(ct).ConfigureAwait(false);
        var (created, errors, numbers) = (0, new List<string>(), new List<string>());
        foreach (var t in due)
        {
            var lines = await db.Set<RecurringJournalLine>().AsNoTracking().Where(l => l.RecurringJournalId == t.Id).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);
            while (t.NextDate <= today && (t.EndDate is null || t.NextDate <= t.EndDate))
            {
                AccountingResult r;
                try
                {
                    r = await accounting.CreateJournalAsync(new CreateJournalRequest(t.NextDate, t.Description, t.Reference, t.BranchId,
                        lines.Select(l => new ManualJournalLine(l.AccountId, l.Debit, l.Credit, l.Description, null)).ToList()), ct: ct).ConfigureAwait(false);
                }
                catch (PeriodLockedException ex)
                {
                    db.ChangeTracker.Clear();
                    db.Attach(t);
                    r = AccountingResult.Fail("ledger.period_locked", ex.Message);
                }

                if (!r.Success)
                {
                    errors.Add($"{t.Description} ({t.NextDate:dd/MM/yyyy}): {r.ErrorMessage}");
                    break;
                }

                (created, t.NextDate) = (created + 1, t.NextAfter(t.NextDate));
                numbers.Add(r.Number!);
            }

            if (t.EndDate is { } end && t.NextDate > end)
            {
                t.IsActive = false;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return new JournalImportReport(due.Count, created, [], errors, numbers);
    }

    // ---- import ------------------------------------------------------------------------------

    /// <summary>
    /// Journals from a CSV file: rows with the same reference make one journal. A reference already
    /// used by a manual journal is a duplicate (skipped, listed in red); each journal is checked on
    /// its own, so one wrong journal doesn't stop the others.
    /// </summary>
    public async Task<JournalImportReport> ImportAsync(ImportJournalsRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var format = string.IsNullOrWhiteSpace(r.DateFormat) ? "dd/MM/yyyy" : r.DateFormat.Trim();
        var rows = (r.Csv ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Skip(r.HasHeader ? 1 : 0).ToList();
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Code, a => a.Id, ct).ConfigureAwait(false);
        var errors = new List<string>();
        var parsed = new List<(int No, DateOnly Date, string Reference, string Text, Guid Account, decimal Debit, decimal Credit)>();
        var no = r.HasHeader ? 1 : 0;
        foreach (var row in rows)
        {
            no++;
            var c = row.Split(row.Count(x => x == ';') >= row.Count(x => x == ',') ? ';' : ',').Select(x => x.Trim().Trim('"')).ToArray();
            if (c.Length < 6 || !DateOnly.TryParseExact(c[0], format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                errors.Add($"Line {no}: can't be read ({row}).");
                continue;
            }

            if (!accounts.TryGetValue(c[3], out var account))
            {
                errors.Add($"Line {no}: account {c[3]} doesn't exist.");
                continue;
            }

            parsed.Add((no, date, c[1].Length == 0 ? $"{c[0]} {c[2]}" : c[1], c[2], account, Num(c[4]), Num(c[5])));
        }

        var used = await db.Set<Journal>().AsNoTracking().Where(j => j.SourceType == AccountingService.ManualSource && j.Reference != null).Select(j => j.Reference!)
            .Distinct().ToListAsync(ct).ConfigureAwait(false);
        var duplicates = new List<string>();
        var numbers = new List<string>();
        foreach (var g in parsed.GroupBy(p => p.Reference))
        {
            if (used.Contains(g.Key, StringComparer.OrdinalIgnoreCase))
            {
                duplicates.Add(g.Key);
                continue;
            }

            try
            {
                var first = g.First();
                var result = await accounting.CreateJournalAsync(new CreateJournalRequest(first.Date, first.Text.Length == 0 ? g.Key : first.Text, g.Key, null,
                    g.Select(p => new ManualJournalLine(p.Account, p.Debit, p.Credit, p.Text, null)).ToList()), ct: ct).ConfigureAwait(false);
                if (result.Success)
                {
                    numbers.Add(result.Number!);
                }
                else
                {
                    errors.Add($"{g.Key}: {result.ErrorMessage}");
                }
            }
            catch (PeriodLockedException ex)
            {
                db.ChangeTracker.Clear();
                errors.Add($"{g.Key}: {ex.Message}");
            }
        }

        return new JournalImportReport(rows.Count, numbers.Count, duplicates, errors, numbers);
    }

    private static decimal Num(string s)
    {
        var t = s.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (t.Length == 0)
        {
            return 0;
        }

        if (t.Contains(',', StringComparison.Ordinal) && (!t.Contains('.', StringComparison.Ordinal) || t.LastIndexOf(',') > t.LastIndexOf('.')))
        {
            t = t.Replace(".", string.Empty, StringComparison.Ordinal).Replace(',', '.');
        }
        else
        {
            t = t.Replace(",", string.Empty, StringComparison.Ordinal);
        }

        return decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    // ---- budgets -----------------------------------------------------------------------------

    public async Task<AccountingResult> SaveBudgetAsync(SaveBudgetRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var account = await db.Set<LedgerAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == r.AccountId && a.IsPostable, ct).ConfigureAwait(false);
        if (account is null || account.Class is not (AccountClass.Income or AccountClass.Expense) || r.Months is null || r.Months.Count != 12)
        {
            return AccountingResult.Fail("budget.invalid", "Choose an income or expense account and twelve monthly amounts.");
        }

        var existing = await db.Set<BudgetLine>().Where(b => b.AccountId == r.AccountId && b.BranchId == r.BranchId && b.Year == r.Year && !b.IsDeleted)
            .ToListAsync(ct).ConfigureAwait(false);
        for (var m = 1; m <= 12; m++)
        {
            var line = existing.FirstOrDefault(b => b.Month == m);
            if (line is null)
            {
                db.Add(new BudgetLine(r.AccountId, r.BranchId, r.Year, m, r.Months[m - 1]));
            }
            else
            {
                line.Amount = r.Months[m - 1];
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(r.AccountId);
    }

    /// <summary>Budget vs actual per account and month (actual: income as credit, expenses as debit; closing journals left out).</summary>
    public async Task<IReadOnlyList<BudgetLineDto>> BudgetsAsync(int year, Guid? branchId, string? language, CancellationToken ct = default)
    {
        var budgets = await db.Set<BudgetLine>().AsNoTracking().Where(b => b.Year == year && b.BranchId == branchId && !b.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
        var ids = budgets.Select(b => b.AccountId).Distinct().ToList();
        var (start, end) = (new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
        var actual = await (from l in db.Set<JournalLine>().AsNoTracking()
                            join j in db.Set<Journal>().AsNoTracking() on l.JournalId equals j.Id
                            where ids.Contains(l.AccountId) && l.Date >= start && l.Date <= end && j.Kind != JournalKind.Closing && (branchId == null || l.BranchId == branchId)
                            group l by new { l.AccountId, l.Date.Month } into g
                            select new { g.Key.AccountId, g.Key.Month, B = g.Sum(l => l.Debit - l.Credit) }).ToListAsync(ct).ConfigureAwait(false);
        var accounts = (await accounting.AccountsAsync(language, ct).ConfigureAwait(false)).ToDictionary(a => a.Id);
        return budgets.OrderBy(b => accounts[b.AccountId].Code, StringComparer.Ordinal).ThenBy(b => b.Month).Select(b =>
        {
            var a = accounts[b.AccountId];
            var raw = actual.FirstOrDefault(x => x.AccountId == b.AccountId && x.Month == b.Month)?.B ?? 0;
            return new BudgetLineDto(a.Id, a.Code, a.Name, b.Month, b.Amount, a.Class == (int)AccountClass.Income ? -raw : raw);
        }).ToList();
    }
}
