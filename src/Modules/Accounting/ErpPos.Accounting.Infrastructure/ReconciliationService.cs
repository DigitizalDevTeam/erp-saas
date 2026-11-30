using System.Globalization;
using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Domain;
using ErpPos.Platform.Data;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Accounting.Infrastructure;

/// <summary>
/// VAT settlement and bank reconciliation (PHASE-04 part 3). Settlement moves a month's output and
/// input VAT to the settlement account (4435) in one journal (without tax codes, so the VAT return
/// doesn't count it twice). Reconciliation imports a bank statement (CSV presets), matches its lines
/// to the bank account's ledger lines (same amount, date within a few days) and shows the difference.
/// </summary>
public sealed class ReconciliationService(ErpPosDbContext db, IClock clock, ICurrentActor actor)
{
    public const string SettlementSource = "vat_settle";
    private const int MatchDays = 5;

    // ---- VAT settlement ----------------------------------------------------------------------

    public async Task<AccountingResult> SettleVatAsync(VatSettlementRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Month is < 1 or > 12)
        {
            return AccountingResult.Fail("vat.month", "Choose the month.");
        }

        var from = new DateOnly(r.Year, r.Month, 1);
        var to = from.AddMonths(1).AddDays(-1);
        var key = new Guid(from.Year, (short)from.Month, 0, new byte[8]); // one source id per month
        if (await db.Set<Journal>().AnyAsync(j => j.SourceType == SettlementSource && j.SourceId == key && j.Status == JournalStatus.Posted && j.ReversalOfId == null, ct)
                .ConfigureAwait(false))
        {
            return AccountingResult.Fail("vat.settled", "This month's VAT is already settled.");
        }

        var resolver = await MappingResolver.LoadAsync(db, ct).ConfigureAwait(false);
        var output = resolver.AccountsFor(MappingKeys.SalesVatOutput).ToList();
        var input = resolver.AccountsFor(MappingKeys.PurchasesVatInput).ToList();
        var balances = await db.Set<JournalLine>().AsNoTracking()
            .Where(l => l.Date >= from && l.Date <= to && l.TaxCodeId != null && (output.Contains(l.AccountId) || input.Contains(l.AccountId)))
            .GroupBy(l => l.AccountId).Select(g => new { g.Key, B = g.Sum(l => l.Debit - l.Credit) }).ToListAsync(ct).ConfigureAwait(false);
        if (balances.All(b => b.B == 0))
        {
            return AccountingResult.Fail("vat.nothing", "There is no VAT to settle for this month.");
        }

        var draft = new JournalDraft(JournalKind.General, to, $"VAT settlement {from:MM/yyyy}", SettlementSource, key) { Reference = $"IVA {from:MM/yyyy}" };
        foreach (var b in balances.Where(b => b.B != 0))
        {
            draft.Add(new DraftLine(b.Key, -b.B) { Description = "VAT settlement" });
        }

        // Positive = VAT to pay (credit on the settlement account), negative = VAT to recover.
        draft.Add(new DraftLine(resolver.Resolve(MappingKeys.VatSettlement), balances.Sum(b => b.B)) { Description = "VAT settlement" });
        var written = await LedgerWriter.AddAsync(db, [draft], resolver.Accounts, clock.UtcNow.UtcDateTime, actor.UserId, ct).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(written[0].Id, written[0].Number);
    }

    // ---- bank statements ---------------------------------------------------------------------

    public async Task<AccountingResult> ImportAsync(ImportStatementRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var account = await db.Set<LedgerAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == r.AccountId && a.IsPostable, ct).ConfigureAwait(false);
        if (account is null)
        {
            return AccountingResult.Fail("bank.account", "Choose the bank account (a ledger account that takes postings).");
        }

        var format = string.IsNullOrWhiteSpace(r.DateFormat) ? "dd/MM/yyyy" : r.DateFormat.Trim();
        var parsed = new List<(DateOnly Date, string Text, decimal Amount, string? Reference)>();
        var rows = (r.Csv ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Skip(r.HasHeader ? 1 : 0).ToList();
        var no = r.HasHeader ? 1 : 0;
        foreach (var row in rows)
        {
            no++;
            var cells = Split(row);
            try
            {
                parsed.Add(r.Preset switch
                {
                    1 => (Date(cells[0], format), cells[1], Amount(cells[3]) - Amount(cells[2]), null),
                    2 => (Date(cells[0], format), cells[2], Amount(cells[3]), cells[1]),
                    _ => (Date(cells[0], format), cells[1], Amount(cells[2]), null),
                });
            }
            catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException or ArgumentOutOfRangeException)
            {
                return AccountingResult.Fail("bank.file", $"Line {no} of the file can't be read: {row}");
            }
        }

        if (parsed.Count == 0)
        {
            return AccountingResult.Fail("bank.empty", "The file has no statement lines.");
        }

        var statement = new BankStatement(account.Id, parsed.Min(p => p.Date), parsed.Max(p => p.Date), r.ClosingBalance, r.FileName);
        db.Add(statement);
        foreach (var p in parsed)
        {
            db.Add(new BankStatementLine(statement.Id, p.Date, p.Text.Length > 200 ? p.Text[..200] : p.Text, p.Amount, p.Reference));
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await AutoMatchAsync(statement.Id, ct).ConfigureAwait(false);
        return AccountingResult.Ok(statement.Id);
    }

    private static string[] Split(string row)
    {
        var separator = row.Count(c => c == ';') >= row.Count(c => c == ',') ? ';' : ',';
        return row.Split(separator).Select(c => c.Trim().Trim('"')).ToArray();
    }

    private static DateOnly Date(string s, string format) => DateOnly.ParseExact(s.Trim(), format, CultureInfo.InvariantCulture);

    /// <summary>Accepts "1 234,56", "1,234.56", "-50" and an empty cell (zero).</summary>
    private static decimal Amount(string s)
    {
        var t = s.Replace(" ", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal);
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

        return decimal.Parse(t, NumberStyles.Number, CultureInfo.InvariantCulture);
    }

    /// <summary>Matches unmatched statement lines to unmatched ledger lines with the same amount, nearest date first (within a few days).</summary>
    public async Task<AccountingResult> AutoMatchAsync(Guid statementId, CancellationToken ct = default)
    {
        var statement = await db.Set<BankStatement>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == statementId, ct).ConfigureAwait(false);
        if (statement is null)
        {
            return AccountingResult.Fail("bank.not_found", "Statement not found.");
        }

        var lines = await db.Set<BankStatementLine>().Where(l => l.StatementId == statementId && l.MatchedJournalLineId == null).ToListAsync(ct).ConfigureAwait(false);
        var open = await OpenLedgerAsync(statement.AccountId, statement.FromDate.AddDays(-MatchDays), statement.ToDate.AddDays(MatchDays), ct).ConfigureAwait(false);
        var matched = 0;
        foreach (var line in lines.OrderBy(l => l.Date))
        {
            var candidate = open.Where(o => o.Amount == line.Amount && Math.Abs(o.Date.DayNumber - line.Date.DayNumber) <= MatchDays)
                .OrderBy(o => Math.Abs(o.Date.DayNumber - line.Date.DayNumber)).FirstOrDefault();
            if (candidate is not null)
            {
                line.MatchedJournalLineId = candidate.JournalLineId;
                open.Remove(candidate);
                matched++;
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(statementId, matched.ToString(CultureInfo.InvariantCulture));
    }

    public async Task<AccountingResult> MatchAsync(Guid lineId, MatchLineRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var line = await db.Set<BankStatementLine>().FirstOrDefaultAsync(l => l.Id == lineId, ct).ConfigureAwait(false);
        if (line is null)
        {
            return AccountingResult.Fail("bank.not_found", "Statement line not found.");
        }

        if (r.JournalLineId is { } jl)
        {
            var statement = await db.Set<BankStatement>().AsNoTracking().FirstAsync(s => s.Id == line.StatementId, ct).ConfigureAwait(false);
            var ledger = await db.Set<JournalLine>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == jl && l.AccountId == statement.AccountId, ct).ConfigureAwait(false);
            if (ledger is null || await db.Set<BankStatementLine>().AnyAsync(l => l.MatchedJournalLineId == jl && l.Id != lineId, ct).ConfigureAwait(false))
            {
                return AccountingResult.Fail("bank.match", "Choose a line of this bank account that is not matched yet.");
            }

            if (ledger.Debit - ledger.Credit != line.Amount)
            {
                return AccountingResult.Fail("bank.amount", "The amounts are different.");
            }
        }

        line.MatchedJournalLineId = r.JournalLineId;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(line.Id);
    }

    private async Task<List<OpenLedgerLineDto>> OpenLedgerAsync(Guid accountId, DateOnly start, DateOnly end, CancellationToken ct)
    {
        var matched = db.Set<BankStatementLine>().Where(l => l.MatchedJournalLineId != null).Select(l => l.MatchedJournalLineId!.Value);
        var rows = await (from l in db.Set<JournalLine>().AsNoTracking()
                          join j in db.Set<Journal>().AsNoTracking() on l.JournalId equals j.Id
                          where l.AccountId == accountId && l.Date >= start && l.Date <= end && !matched.Contains(l.Id)
                          orderby l.Date
                          select new { l.Id, l.Date, j.Seq, j.Kind, j.Description, l.Debit, l.Credit }).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(x => new OpenLedgerLineDto(x.Id, x.Date, $"{Journal.Prefix(x.Kind)}{x.Seq:D6}", x.Description, x.Debit - x.Credit)).ToList();
    }

    public async Task<IReadOnlyList<BankStatementDto>> StatementsAsync(Guid? accountId, CancellationToken ct = default)
    {
        var statements = await db.Set<BankStatement>().AsNoTracking().Where(s => accountId == null || s.AccountId == accountId).OrderByDescending(s => s.ToDate)
            .ToListAsync(ct).ConfigureAwait(false);
        var ids = statements.Select(s => s.Id).ToList();
        var counts = await db.Set<BankStatementLine>().AsNoTracking().Where(l => ids.Contains(l.StatementId)).GroupBy(l => l.StatementId)
            .Select(g => new { g.Key, All = g.Count(), Matched = g.Count(l => l.MatchedJournalLineId != null) }).ToDictionaryAsync(x => x.Key, ct).ConfigureAwait(false);
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, a => $"{a.Code} {a.Name}", ct).ConfigureAwait(false);
        return statements.Select(s => new BankStatementDto(s.Id, s.AccountId, accounts.GetValueOrDefault(s.AccountId) ?? "?", s.FromDate, s.ToDate, s.ClosingBalance,
            counts.TryGetValue(s.Id, out var c) ? c.All : 0, counts.TryGetValue(s.Id, out var m) ? m.Matched : 0, s.FileName)).ToList();
    }

    public async Task<ReconciliationDto?> ReconciliationAsync(Guid statementId, CancellationToken ct = default)
    {
        var dto = (await StatementsAsync(null, ct).ConfigureAwait(false)).FirstOrDefault(s => s.Id == statementId);
        if (dto is null)
        {
            return null;
        }

        var lines = await db.Set<BankStatementLine>().AsNoTracking().Where(l => l.StatementId == statementId).OrderBy(l => l.Date).ToListAsync(ct).ConfigureAwait(false);
        var matchedIds = lines.Where(l => l.MatchedJournalLineId != null).Select(l => l.MatchedJournalLineId!.Value).ToList();
        var matchedText = await (from l in db.Set<JournalLine>().AsNoTracking()
                                 join j in db.Set<Journal>().AsNoTracking() on l.JournalId equals j.Id
                                 where matchedIds.Contains(l.Id)
                                 select new { l.Id, j.Seq, j.Kind, j.Description }).ToDictionaryAsync(x => x.Id, x => $"{Journal.Prefix(x.Kind)}{x.Seq:D6} {x.Description}", ct)
            .ConfigureAwait(false);
        var ledgerBalance = await db.Set<JournalLine>().AsNoTracking().Where(l => l.AccountId == dto.AccountId && l.Date <= dto.ToDate)
            .SumAsync(l => l.Debit - l.Credit, ct).ConfigureAwait(false);
        var open = await OpenLedgerAsync(dto.AccountId, dto.FromDate.AddDays(-MatchDays), dto.ToDate.AddDays(MatchDays), ct).ConfigureAwait(false);
        return new ReconciliationDto(dto, ledgerBalance, dto.ClosingBalance - ledgerBalance,
            lines.Select(l => new StatementLineDto(l.Id, l.Date, l.Description, l.Reference, l.Amount, l.MatchedJournalLineId,
                l.MatchedJournalLineId is { } m ? matchedText.GetValueOrDefault(m) : null)).ToList(), open);
    }
}
