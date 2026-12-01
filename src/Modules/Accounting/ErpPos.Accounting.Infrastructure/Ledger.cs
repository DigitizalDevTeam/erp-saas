using System.Data;
using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Domain;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ErpPos.Accounting.Infrastructure;

/// <summary>A key has no account for this case: the posting is refused (ACCOUNTING §3.3, no hard-coded codes).</summary>
public sealed class MappingMissingException(string key) : InvalidOperationException($"Account mapping '{key}' has no account. Set it on the Account Mapping screen.")
{
    public string Key { get; } = key;
}

/// <summary>Which locked periods a posting may go into.</summary>
public enum PostingGate
{
    /// <summary>Open periods only (documents, POS, ordinary manual journals).</summary>
    Normal = 0,

    /// <summary>Also soft-locked periods (a user with the period-override permission).</summary>
    AllowSoftLocked = 1,

    /// <summary>Any period: only the year-end closing itself.</summary>
    IgnoreLocks = 2,
}

/// <summary>The date falls in a closed (or soft-locked) period: nothing is saved.</summary>
public sealed class PeriodLockedException(DateOnly date, PeriodStatus status)
    : InvalidOperationException($"The period of {date:dd/MM/yyyy} is {(status == PeriodStatus.Closed ? "closed" : "locked")}; nothing can be posted on that date.")
{
    public DateOnly Date { get; } = date;
}

/// <summary>A journal that doesn't balance or uses a wrong account is refused, never plugged (fixes A3).</summary>
public sealed class JournalRejectedException(string message) : InvalidOperationException(message);

/// <summary>Business mapping lookup: most specific scope wins, then the company default.</summary>
public sealed class MappingResolver
{
    private readonly Dictionary<(string Key, string? Scope, Guid? Id), Guid> _map;

    private MappingResolver(Dictionary<(string, string?, Guid?), Guid> map, IReadOnlyDictionary<Guid, LedgerAccount> accounts)
    {
        _map = map;
        Accounts = accounts;
    }

    public IReadOnlyDictionary<Guid, LedgerAccount> Accounts { get; }

    public static async Task<MappingResolver> LoadAsync(DbContext db, CancellationToken ct)
    {
        var rows = await db.Set<AccountMapping>().AsNoTracking().Where(m => !m.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, ct).ConfigureAwait(false);
        var map = new Dictionary<(string, string?, Guid?), Guid>();
        foreach (var r in rows)
        {
            map[(r.Key, r.ScopeType, r.ScopeId)] = r.AccountId;
        }

        return new MappingResolver(map, accounts);
    }

    /// <summary>The account for <paramref name="key"/>; scopes are tried in the order given (null ids skipped).</summary>
    public Guid Resolve(string key, params (string Scope, Guid? Id)[] scopes)
    {
        foreach (var (scope, id) in scopes)
        {
            if (id is not null && _map.TryGetValue((key, scope, id), out var scoped))
            {
                return scoped;
            }
        }

        return _map.TryGetValue((key, null, null), out var account) ? account : throw new MappingMissingException(key);
    }

    public bool HasDefault(string key) => _map.ContainsKey((key, null, null));

    /// <summary>Every account the key points to (default and overrides).</summary>
    public HashSet<Guid> AccountsFor(string key) => _map.Where(m => m.Key.Key == key).Select(m => m.Value).ToHashSet();
}

/// <summary>A journal line before it's written.</summary>
public sealed record DraftLine(Guid AccountId, decimal Amount)
{
    /// <summary>Positive = debit, negative = credit.</summary>
    public decimal Amount { get; init; } = Amount;

    public Guid? BranchId { get; init; }

    public PartyType? PartyType { get; init; }

    public Guid? PartyId { get; init; }

    public Guid? TaxCodeId { get; init; }

    public decimal? TaxBase { get; init; }

    public Guid? ProductId { get; init; }

    /// <summary>Cost centre (null = the branch's cost centre for income / expense accounts, when it has one).</summary>
    public Guid? CostCentreId { get; init; }

    public string? Description { get; init; }

    public Guid? SourceLineId { get; init; }
}

public sealed class JournalDraft(JournalKind kind, DateOnly date, string description, string sourceType, Guid sourceId)
{
    public JournalKind Kind { get; set; } = kind;

    public DateOnly Date { get; } = date;

    public string Description { get; set; } = description;

    public string SourceType { get; } = sourceType;

    public Guid SourceId { get; } = sourceId;

    public string? Reference { get; set; }

    public Guid? BranchId { get; set; }

    public Guid? ReversalOfId { get; set; }

    public List<DraftLine> Lines { get; } = [];

    public void Add(DraftLine line)
    {
        if (line.Amount != 0)
        {
            Lines.Add(line);
        }
    }

    /// <summary>Two lines: debit one account, credit another.</summary>
    public void Pair(Guid debit, Guid credit, decimal amount, DraftLine template)
    {
        Add(template with { AccountId = debit, Amount = amount });
        Add(template with { AccountId = credit, Amount = -amount, PartyType = null, PartyId = null, TaxCodeId = null, TaxBase = null });
    }
}

/// <summary>Writes journals: checks them, numbers them and adds them to the context (saved by the caller's save).</summary>
public static class LedgerWriter
{
    public const string CounterName = "journal";

    public static async Task<IReadOnlyList<Journal>> AddAsync(DbContext db, IReadOnlyList<JournalDraft> drafts, IReadOnlyDictionary<Guid, LedgerAccount> accounts,
        DateTime nowUtc, Guid? userId, CancellationToken ct, PostingGate gate = PostingGate.Normal)
    {
        var ready = new List<(JournalDraft Draft, List<DraftLine> Lines)>();
        foreach (var d in drafts)
        {
            var lines = d.Lines.Select(l => l with { Amount = Math.Round(l.Amount, Money.StoragePrecision) }).Where(l => l.Amount != 0).ToList();
            if (lines.Count == 0)
            {
                continue;
            }

            var sum = lines.Sum(l => l.Amount);
            if (sum != 0)
            {
                throw new JournalRejectedException($"Journal for {d.SourceType} {d.Reference} does not balance (difference {sum:N4}).");
            }

            foreach (var l in lines)
            {
                if (!accounts.TryGetValue(l.AccountId, out var a) || !a.IsPostable || !a.IsActive || a.IsDeleted)
                {
                    throw new JournalRejectedException($"Account {(a is null ? l.AccountId.ToString() : a.Code)} can't take postings (inactive or a header account).");
                }
            }

            ready.Add((d, lines));
        }

        if (ready.Count == 0)
        {
            return [];
        }

        await CheckPeriodsAsync(db, ready.Select(r => r.Draft.Date).Distinct().ToList(), gate, ct).ConfigureAwait(false);

        var first = await ReserveAsync(db, ready.Count, ct).ConfigureAwait(false);

        // Cost centres linked to a branch tag that branch's income and expense lines (PHASE-06 module 14).
        var branchCentre = (await db.Set<CostCentre>().AsNoTracking().Where(c => c.IsActive && c.BranchId != null).Select(c => new { c.BranchId, c.Id, c.Code })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(c => c.BranchId!.Value).ToDictionary(g => g.Key, g => g.OrderBy(c => c.Code, StringComparer.Ordinal).First().Id);
        Guid? CentreOf(DraftLine l, Guid? branch) =>
            l.CostCentreId ?? (branch is { } b && branchCentre.TryGetValue(b, out var c) && accounts.TryGetValue(l.AccountId, out var a)
                               && a.Class is AccountClass.Expense or AccountClass.Income ? c : null);

        var written = new List<Journal>();
        foreach (var (d, lines) in ready)
        {
            var journal = new Journal(d.Kind, d.Date, Clip(d.Description, 300)!, d.SourceType, d.SourceId, nowUtc, userId)
            {
                BranchId = d.BranchId ?? lines.Select(l => l.BranchId).FirstOrDefault(b => b is not null),
                Reference = Clip(d.Reference, 60),
                ReversalOfId = d.ReversalOfId,
                Total = lines.Where(l => l.Amount > 0).Sum(l => l.Amount),
            };
            journal.AssignSeq(first + written.Count);
            db.Add(journal);
            var no = 0;
            foreach (var l in lines)
            {
                db.Add(new JournalLine(journal.Id, ++no, l.AccountId, l.Amount > 0 ? l.Amount : 0, l.Amount < 0 ? -l.Amount : 0)
                {
                    Date = d.Date,
                    BranchId = l.BranchId ?? journal.BranchId,
                    PartyType = l.PartyType,
                    PartyId = l.PartyId,
                    TaxCodeId = l.TaxCodeId,
                    TaxBase = l.TaxBase,
                    ProductId = l.ProductId,
                    CostCentreId = CentreOf(l, l.BranchId ?? journal.BranchId),
                    Description = Clip(l.Description, 200),
                    SourceLineId = l.SourceLineId,
                });
            }

            written.Add(journal);
        }

        return written;
    }

    /// <summary>
    /// Refuses posting into a closed period, and into a soft-locked one unless the caller may override.
    /// Dates outside every fiscal year are allowed (no year set up yet).
    /// </summary>
    private static async Task CheckPeriodsAsync(DbContext db, List<DateOnly> dates, PostingGate gate, CancellationToken ct)
    {
        if (gate == PostingGate.IgnoreLocks || db.Model.FindEntityType(typeof(FiscalPeriod)) is null || dates.Count == 0)
        {
            return;
        }

        var (min, max) = (dates.Min(), dates.Max());
        var periods = await db.Set<FiscalPeriod>().AsNoTracking().Where(p => p.StartDate <= max && p.EndDate >= min && p.Status != PeriodStatus.Open && !p.IsDeleted)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var date in dates)
        {
            var p = periods.FirstOrDefault(x => x.StartDate <= date && x.EndDate >= date);
            if (p is { Status: PeriodStatus.Closed } || (p is { Status: PeriodStatus.SoftLocked } && gate != PostingGate.AllowSoftLocked))
            {
                throw new PeriodLockedException(date, p.Status);
            }
        }
    }

    internal static string? Clip(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    /// <summary>
    /// Takes <paramref name="count"/> journal numbers in one atomic statement (safe with several
    /// PCs posting at once, with or without an open transaction). Numbers of a failed save are lost.
    /// </summary>
    private static async Task<long> ReserveAsync(DbContext db, int count, CancellationToken ct)
    {
        if (!db.Database.IsRelational())
        {
            // Unit tests (in-memory provider).
            var saved = await db.Set<Journal>().AsNoTracking().Select(j => (long?)j.Seq).MaxAsync(ct).ConfigureAwait(false) ?? 0;
            var local = db.ChangeTracker.Entries<Journal>().Select(e => e.Entity.Seq).DefaultIfEmpty(0).Max();
            return Math.Max(saved, local) + 1;
        }

        var connection = db.Database.GetDbConnection();
        var opened = false;
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            opened = true;
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText =
                $"INSERT INTO acc_counter (name, `value`) VALUES ('{CounterName}', LAST_INSERT_ID({count})) " +
                $"ON DUPLICATE KEY UPDATE `value` = LAST_INSERT_ID(`value` + {count}); SELECT LAST_INSERT_ID();";
            var last = Convert.ToInt64(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
            return last - count + 1;
        }
        finally
        {
            if (opened)
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }
    }
}
