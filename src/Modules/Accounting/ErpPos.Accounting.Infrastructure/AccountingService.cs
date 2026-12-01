using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Domain;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.Sales.Domain;
using ErpPos.Settings.Domain;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Accounting.Infrastructure;

/// <summary>Accounting core (Phase 2 part 4): chart, account mapping, journals, trial balance and account ledger.</summary>
public sealed class AccountingService(ErpPosDbContext db, IClock clock, ICurrentActor actor)
{
    public const string ManualSource = "manual";

    // ---- seed --------------------------------------------------------------------------------

    /// <summary>Seeds the PGC-NIRF chart (first run) and a company default for every mapping key that has none.</summary>
    public async Task EnsureDefaultsAsync(CancellationToken ct = default)
    {
        // First run: the whole chart. Later versions: only seeded accounts that don't exist yet (a code the
        // user deleted or renamed is not brought back if another account took it).
        var byCode = await db.Set<LedgerAccount>().ToDictionaryAsync(a => a.Code, ct).ConfigureAwait(false);
        var added = new List<LedgerAccount>();
        foreach (var row in SeedChart.Rows.Where(r => !byCode.ContainsKey(r.Code)))
        {
            var parent = SeedChart.ParentOf(row.Code) is { } p && byCode.TryGetValue(p, out var found) ? found : null;
            if (parent is { IsPostable: true } && await db.Set<JournalLine>().AnyAsync(l => l.AccountId == parent.Id, ct).ConfigureAwait(false))
            {
                continue; // the parent already has postings: it can't become a header
            }

            var account = new LedgerAccount(row.Code, row.Pt, row.Class, parent?.Id, (parent?.Level ?? 0) + 1) { IsControl = row.Control, AllowManual = !row.Control };
            byCode[row.Code] = account;
            added.Add(account);
            db.Add(account);
            db.Add(new AccountName(account.Id, "en", row.En));
            db.Add(new AccountName(account.Id, "pt", row.Pt));
        }

        if (added.Count > 0)
        {
            foreach (var a in byCode.Values)
            {
                a.IsPostable = !byCode.Values.Any(c => c.ParentId == a.Id);
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Code, a => a.Id, ct).ConfigureAwait(false);
        var defaults = await db.Set<AccountMapping>().AsNoTracking().Where(m => m.ScopeType == null).Select(m => m.Key).ToListAsync(ct).ConfigureAwait(false);
        var keysAdded = false;
        foreach (var key in MappingKeys.All.Where(k => !defaults.Contains(k.Code)))
        {
            if (accounts.TryGetValue(key.DefaultCode, out var id))
            {
                db.Add(new AccountMapping(key.Code, null, null, id));
                keysAdded = true;
            }
        }

        if (keysAdded)
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    // ---- chart -------------------------------------------------------------------------------

    public async Task<IReadOnlyList<LedgerAccountDto>> AccountsAsync(string? language, CancellationToken ct = default)
    {
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().Where(a => !a.IsDeleted).OrderBy(a => a.Code).ToListAsync(ct).ConfigureAwait(false);
        var names = await NamesAsync(language, ct).ConfigureAwait(false);
        return accounts.Select(a => Dto(a, names)).ToList();
    }

    public async Task<AccountingResult> SaveAccountAsync(Guid? id, SaveLedgerAccountRequest r, string? language, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var code = (r.Code ?? string.Empty).Trim();
        if (code.Length == 0 || string.IsNullOrWhiteSpace(r.Name) || !Enum.IsDefined(typeof(AccountClass), r.Class))
        {
            return AccountingResult.Fail("account.invalid", "Enter a code, a name and the class.");
        }

        if (await db.Set<LedgerAccount>().AnyAsync(a => a.Code == code && a.Id != id, ct).ConfigureAwait(false))
        {
            return AccountingResult.Fail("account.code", "Another account has this code.");
        }

        var parent = r.ParentId is { } pid ? await db.Set<LedgerAccount>().FirstOrDefaultAsync(a => a.Id == pid, ct).ConfigureAwait(false) : null;
        if (r.ParentId is not null && (parent is null || parent.Id == id || !code.StartsWith(parent.Code, StringComparison.Ordinal) || code == parent.Code))
        {
            return AccountingResult.Fail("account.parent", "A sub-account's code starts with its parent's code.");
        }

        var account = id is { } existing ? await db.Set<LedgerAccount>().FirstOrDefaultAsync(a => a.Id == existing, ct).ConfigureAwait(false) : null;
        if (id is not null && account is null)
        {
            return AccountingResult.Fail("account.not_found", "Account not found.");
        }

        var used = account is not null && await db.Set<JournalLine>().AnyAsync(l => l.AccountId == account.Id, ct).ConfigureAwait(false);
        if (account is null)
        {
            if (parent is not null && await db.Set<JournalLine>().AnyAsync(l => l.AccountId == parent.Id, ct).ConfigureAwait(false))
            {
                return AccountingResult.Fail("account.parent_used", "The parent already has postings; it can't get sub-accounts.");
            }

            account = new LedgerAccount(code, r.Name.Trim(), (AccountClass)r.Class, parent?.Id, (parent?.Level ?? 0) + 1);
            db.Add(account);
            if (parent is not null)
            {
                parent.IsPostable = false;
            }
        }
        else
        {
            if (used && (account.Code != code || (int)account.Class != r.Class))
            {
                return AccountingResult.Fail("account.used", "The account has postings: its code and class can't change.");
            }

            (account.Code, account.Class, account.ParentId, account.Level) = (code, (AccountClass)r.Class, parent?.Id, (parent?.Level ?? 0) + 1);
        }

        if (!r.IsActive && await db.Set<AccountMapping>().AnyAsync(m => m.AccountId == account.Id, ct).ConfigureAwait(false))
        {
            return AccountingResult.Fail("account.mapped", "The account is used in the account mapping; change the mapping first.");
        }

        (account.AllowManual, account.IsControl, account.IsActive) = (r.AllowManual && !r.IsControl, r.IsControl, r.IsActive);

        // The name typed is the name in the language of the PC that saved it; the main name follows Portuguese.
        var lang = Lang(language);
        var name = await db.Set<AccountName>().FirstOrDefaultAsync(n => n.AccountId == account.Id && n.Language == lang, ct).ConfigureAwait(false);
        if (name is null)
        {
            db.Add(new AccountName(account.Id, lang, r.Name.Trim()));
        }
        else
        {
            name.Name = r.Name.Trim();
        }

        if (lang == "pt" || db.Entry(account).State == EntityState.Added)
        {
            account.Name = r.Name.Trim();
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(account.Id, account.Code);
    }

    // ---- mapping -----------------------------------------------------------------------------

    public async Task<IReadOnlyList<MappingKeyDto>> MappingAsync(string? language, CancellationToken ct = default)
    {
        var rows = await db.Set<AccountMapping>().AsNoTracking().Where(m => !m.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, ct).ConfigureAwait(false);
        var names = await NamesAsync(language, ct).ConfigureAwait(false);
        var scopeNames = await ScopeNamesAsync(rows.Where(r => r.ScopeId is not null).ToList(), ct).ConfigureAwait(false);
        MappingRowDto Row(AccountMapping m)
        {
            var a = accounts[m.AccountId];
            return new MappingRowDto(m.Id, m.Key, m.ScopeType, m.ScopeId, m.ScopeId is { } s ? scopeNames.GetValueOrDefault(s) ?? "?" : null, a.Id, a.Code,
                names.GetValueOrDefault(a.Id) ?? a.Name);
        }

        return MappingKeys.All.Select(k => new MappingKeyDto(k.Code, k.Module, k.Scopes, k.MustBeZero,
            rows.FirstOrDefault(r => r.Key == k.Code && r.ScopeType == null) is { } d ? Row(d) : null,
            rows.Where(r => r.Key == k.Code && r.ScopeType != null).Select(Row).OrderBy(r => r.ScopeType).ThenBy(r => r.ScopeName).ToList())).ToList();
    }

    public async Task<AccountingResult> SaveMappingAsync(SaveMappingRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var key = MappingKeys.Find(r.Key);
        if (key is null)
        {
            return AccountingResult.Fail("mapping.key", "Unknown mapping key.");
        }

        var scoped = r.ScopeType is not null;
        if (scoped && (r.ScopeId is null || !key.Scopes.Contains(r.ScopeType!)))
        {
            return AccountingResult.Fail("mapping.scope", "This key can't be set for that kind of record.");
        }

        var row = await db.Set<AccountMapping>().FirstOrDefaultAsync(m => m.Key == key.Code && m.ScopeType == r.ScopeType && m.ScopeId == (scoped ? r.ScopeId : null), ct)
            .ConfigureAwait(false);
        if (r.AccountId is not { } accountId)
        {
            if (!scoped)
            {
                return AccountingResult.Fail("mapping.required", "The company account of a key can be changed but not removed.");
            }

            if (row is not null)
            {
                db.Remove(row);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            return AccountingResult.Ok(Guid.Empty);
        }

        var account = await db.Set<LedgerAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, ct).ConfigureAwait(false);
        if (account is not { IsPostable: true, IsActive: true })
        {
            return AccountingResult.Fail("mapping.account", "Choose an active account that takes postings (not a header account).");
        }

        if (row is null)
        {
            row = new AccountMapping(key.Code, r.ScopeType, scoped ? r.ScopeId : null, accountId);
            db.Add(row);
        }
        else
        {
            row.AccountId = accountId;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(row.Id);
    }

    /// <summary>Keys without a company account, and clearing accounts that don't come back to zero.</summary>
    public async Task<MappingCheckDto> CheckAsync(string? language, CancellationToken ct = default)
    {
        var resolver = await MappingResolver.LoadAsync(db, ct).ConfigureAwait(false);
        var missing = MappingKeys.All.Where(k => !resolver.HasDefault(k.Code)).Select(k => k.Code).ToList();
        var names = await NamesAsync(language, ct).ConfigureAwait(false);
        var clearing = new List<ClearingBalanceDto>();
        foreach (var key in MappingKeys.All.Where(k => k.MustBeZero))
        {
            foreach (var id in resolver.AccountsFor(key.Code))
            {
                var balance = await db.Set<JournalLine>().AsNoTracking().Where(l => l.AccountId == id).SumAsync(l => l.Debit - l.Credit, ct).ConfigureAwait(false);
                if (balance != 0 && resolver.Accounts.TryGetValue(id, out var a))
                {
                    clearing.Add(new ClearingBalanceDto(key.Code, a.Code, names.GetValueOrDefault(a.Id) ?? a.Name, balance));
                }
            }
        }

        return new MappingCheckDto(missing, clearing, missing.Count == 0 && clearing.Count == 0);
    }

    // ---- journals ----------------------------------------------------------------------------

    public async Task<IReadOnlyList<JournalSummaryDto>> JournalsAsync(DateOnly from, DateOnly to, string? sourceType, Guid? accountId, CancellationToken ct = default)
    {
        var q = db.Set<Journal>().AsNoTracking().Where(j => j.Date >= from && j.Date <= to);
        if (!string.IsNullOrWhiteSpace(sourceType))
        {
            q = q.Where(j => j.SourceType == sourceType);
        }

        if (accountId is { } acc)
        {
            var ids = db.Set<JournalLine>().Where(l => l.AccountId == acc).Select(l => l.JournalId);
            q = q.Where(j => ids.Contains(j.Id));
        }

        var rows = await q.OrderByDescending(j => j.Date).ThenByDescending(j => j.Seq).Take(1000).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(Summary).ToList();
    }

    public async Task<JournalDto?> JournalAsync(Guid id, string? language, CancellationToken ct = default)
    {
        var j = await db.Set<Journal>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (j is null)
        {
            return null;
        }

        var lines = await db.Set<JournalLine>().AsNoTracking().Where(l => l.JournalId == id).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);
        var ids = lines.Select(l => l.AccountId).Distinct().ToList();
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct).ConfigureAwait(false);
        var names = await NamesAsync(language, ct).ConfigureAwait(false);
        return new JournalDto(Summary(j), j.ReversalOfId, j.ReversedById, lines.Select(l => new JournalLineDto(l.LineNo, l.AccountId, accounts[l.AccountId].Code,
            names.GetValueOrDefault(l.AccountId) ?? accounts[l.AccountId].Name, l.Debit, l.Credit, l.BranchId, (int?)l.PartyType, l.PartyId, l.TaxCodeId,
            l.TaxBase, l.Description)).ToList());
    }

    /// <summary>A manual (or opening) journal: balanced, postable accounts allowed for manual entry, no control accounts.</summary>
    public async Task<AccountingResult> CreateJournalAsync(CreateJournalRequest r, bool canOverrideLocks = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Description) || r.Lines is null || r.Lines.Count < 2)
        {
            return AccountingResult.Fail("journal.invalid", "Enter a description and at least two lines.");
        }

        if (r.Lines.Any(l => l.Debit < 0 || l.Credit < 0 || (l.Debit != 0 && l.Credit != 0) || (l.Debit == 0 && l.Credit == 0)))
        {
            return AccountingResult.Fail("journal.line", "Each line has a debit or a credit above zero, not both.");
        }

        var debit = r.Lines.Sum(l => R(l.Debit));
        var credit = r.Lines.Sum(l => R(l.Credit));
        if (debit != credit)
        {
            return AccountingResult.Fail("journal.unbalanced", $"Debits ({debit:N2}) and credits ({credit:N2}) must be equal.");
        }

        var ids = r.Lines.Select(l => l.AccountId).Distinct().ToList();
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, ct).ConfigureAwait(false);
        var bad = ids.Where(id => !accounts.TryGetValue(id, out var a) || !a.IsPostable || !a.IsActive || !a.AllowManual || a.IsControl).ToList();
        if (bad.Count > 0)
        {
            return AccountingResult.Fail("journal.account", "Some accounts can't take manual postings (header, inactive or control accounts: " +
                string.Join(", ", bad.Select(id => accounts.TryGetValue(id, out var a) ? a.Code : "?")) + ").");
        }

        var id = Ids.New();
        var draft = new JournalDraft(r.Opening ? JournalKind.Opening : JournalKind.General, r.Date, r.Description.Trim(), ManualSource, id)
        {
            Reference = string.IsNullOrWhiteSpace(r.Reference) ? null : r.Reference.Trim(),
            BranchId = r.BranchId,
        };
        foreach (var l in r.Lines)
        {
            draft.Add(new DraftLine(l.AccountId, R(l.Debit) - R(l.Credit))
                { BranchId = l.BranchId ?? r.BranchId, CostCentreId = l.CostCentreId, Description = string.IsNullOrWhiteSpace(l.Description) ? null : l.Description.Trim() });
        }

        var written = await LedgerWriter.AddAsync(db, [draft], accounts, clock.UtcNow.UtcDateTime, actor.UserId, ct, canOverrideLocks ? PostingGate.AllowSoftLocked : PostingGate.Normal).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(written[0].Id, written[0].Number);
    }

    /// <summary>
    /// Reverses a manual journal with a mirror journal. Journals from documents are reversed by
    /// voiding the document, so the document and the books never disagree.
    /// </summary>
    public async Task<AccountingResult> ReverseAsync(Guid id, ReverseJournalRequest r, bool canOverrideLocks = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Reason))
        {
            return AccountingResult.Fail("journal.reason", "Enter why the journal is reversed.");
        }

        var j = await db.Set<Journal>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (j is null)
        {
            return AccountingResult.Fail("journal.not_found", "Journal not found.");
        }

        if (j.SourceType != ManualSource)
        {
            return AccountingResult.Fail("journal.document", "This journal comes from a document; cancel the document instead.");
        }

        if (j.Status == JournalStatus.Reversed || j.ReversalOfId is not null)
        {
            return AccountingResult.Fail("journal.reversed", "This journal is already reversed (or is a reversal).");
        }

        var lines = await db.Set<JournalLine>().AsNoTracking().Where(l => l.JournalId == id).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);
        var draft = new JournalDraft(j.Kind, r.Date ?? DateOnly.FromDateTime(clock.UtcNow.UtcDateTime), "Reversal of " + j.Number + ": " + r.Reason.Trim(),
            ManualSource, j.SourceId) { Reference = j.Reference, BranchId = j.BranchId, ReversalOfId = j.Id };
        foreach (var l in lines)
        {
            draft.Add(new DraftLine(l.AccountId, l.Credit - l.Debit) { BranchId = l.BranchId, Description = l.Description });
        }

        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, ct).ConfigureAwait(false);
        var written = await LedgerWriter.AddAsync(db, [draft], accounts, clock.UtcNow.UtcDateTime, actor.UserId, ct, canOverrideLocks ? PostingGate.AllowSoftLocked : PostingGate.Normal).ConfigureAwait(false);
        (j.Status, j.ReversedById) = (JournalStatus.Reversed, written[0].Id);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(written[0].Id, written[0].Number);
    }

    // ---- reports -----------------------------------------------------------------------------

    public async Task<TrialBalanceDto> TrialBalanceAsync(DateOnly from, DateOnly to, Guid? branchId, string? language, CancellationToken ct = default)
    {
        var lines = db.Set<JournalLine>().AsNoTracking().Where(l => l.Date <= to && (branchId == null || l.BranchId == branchId));
        var before = await lines.Where(l => l.Date < from).GroupBy(l => l.AccountId)
            .Select(g => new { g.Key, D = g.Sum(l => l.Debit), C = g.Sum(l => l.Credit) }).ToDictionaryAsync(x => x.Key, ct).ConfigureAwait(false);
        var period = await lines.Where(l => l.Date >= from).GroupBy(l => l.AccountId)
            .Select(g => new { g.Key, D = g.Sum(l => l.Debit), C = g.Sum(l => l.Credit) }).ToDictionaryAsync(x => x.Key, ct).ConfigureAwait(false);
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().OrderBy(a => a.Code).ToListAsync(ct).ConfigureAwait(false);
        var names = await NamesAsync(language, ct).ConfigureAwait(false);
        var rows = new List<TrialBalanceRowDto>();
        foreach (var a in accounts.Where(a => before.ContainsKey(a.Id) || period.ContainsKey(a.Id)))
        {
            var open = before.TryGetValue(a.Id, out var b) ? b.D - b.C : 0;
            var (d, c) = period.TryGetValue(a.Id, out var p) ? (p.D, p.C) : (0m, 0m);
            var close = open + d - c;
            rows.Add(new TrialBalanceRowDto(a.Id, a.Code, names.GetValueOrDefault(a.Id) ?? a.Name, (int)a.Class, Math.Max(open, 0), Math.Max(-open, 0), d, c,
                Math.Max(close, 0), Math.Max(-close, 0)));
        }

        var totalDebit = rows.Sum(r => r.ClosingDebit);
        var totalCredit = rows.Sum(r => r.ClosingCredit);
        return new TrialBalanceDto(from, to, branchId, rows, totalDebit, totalCredit, totalDebit == totalCredit && rows.Sum(r => r.Debit) == rows.Sum(r => r.Credit));
    }

    public async Task<AccountLedgerDto?> LedgerAsync(Guid accountId, DateOnly from, DateOnly to, Guid? branchId, string? language, CancellationToken ct = default)
    {
        var account = await db.Set<LedgerAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, ct).ConfigureAwait(false);
        if (account is null)
        {
            return null;
        }

        var q = db.Set<JournalLine>().AsNoTracking().Where(l => l.AccountId == accountId && (branchId == null || l.BranchId == branchId));
        var opening = await q.Where(l => l.Date < from).SumAsync(l => l.Debit - l.Credit, ct).ConfigureAwait(false);
        var lines = await q.Where(l => l.Date >= from && l.Date <= to).ToListAsync(ct).ConfigureAwait(false);
        var journalIds = lines.Select(l => l.JournalId).Distinct().ToList();
        var journals = await db.Set<Journal>().AsNoTracking().Where(j => journalIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id, ct).ConfigureAwait(false);
        var running = opening;
        var rows = lines.OrderBy(l => l.Date).ThenBy(l => journals[l.JournalId].Seq).ThenBy(l => l.LineNo).Select(l =>
        {
            running += l.Debit - l.Credit;
            var j = journals[l.JournalId];
            return new LedgerRowDto(j.Id, j.Number, l.Date, l.Description is { } text ? $"{j.Description} · {text}" : j.Description, j.Reference, l.Debit, l.Credit, running);
        }).ToList();
        var names = await NamesAsync(language, ct).ConfigureAwait(false);
        var debit = lines.Sum(l => l.Debit);
        var credit = lines.Sum(l => l.Credit);
        return new AccountLedgerDto(Dto(account, names), from, to, opening, debit, credit, opening + debit - credit, rows);
    }

    // ---- helpers -----------------------------------------------------------------------------

    private static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    private static string Lang(string? language) =>
        string.IsNullOrWhiteSpace(language) || language.Trim().Length < 2 ? "pt" : language.Trim().ToLowerInvariant()[..2];

    private async Task<Dictionary<Guid, string>> NamesAsync(string? language, CancellationToken ct)
    {
        var lang = Lang(language);
        return await db.Set<AccountName>().AsNoTracking().Where(n => n.Language == lang).ToDictionaryAsync(n => n.AccountId, n => n.Name, ct).ConfigureAwait(false);
    }

    private async Task<Dictionary<Guid, string>> ScopeNamesAsync(List<AccountMapping> rows, CancellationToken ct)
    {
        var result = new Dictionary<Guid, string>();
        async Task Add<T>(string scope, Func<IQueryable<T>, List<Guid>, Task<Dictionary<Guid, string>>> load)
            where T : class
        {
            var ids = rows.Where(r => r.ScopeType == scope).Select(r => r.ScopeId!.Value).Distinct().ToList();
            if (ids.Count == 0 || db.Model.FindEntityType(typeof(T)) is null)
            {
                return;
            }

            foreach (var (k, v) in await load(db.Set<T>().AsNoTracking(), ids).ConfigureAwait(false))
            {
                result[k] = v;
            }
        }

        await Add<Product>(MappingScopes.Product, (q, ids) => q.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Code + " " + x.Name, ct)).ConfigureAwait(false);
        await Add<Category>(MappingScopes.Category, (q, ids) => q.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct)).ConfigureAwait(false);
        await Add<Warehouse>(MappingScopes.Warehouse, (q, ids) => q.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct)).ConfigureAwait(false);
        await Add<Branch>(MappingScopes.Branch, (q, ids) => q.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct)).ConfigureAwait(false);
        await Add<PaymentMethod>(MappingScopes.PaymentMethod, (q, ids) => q.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct)).ConfigureAwait(false);
        await Add<TaxCode>(MappingScopes.TaxCode, (q, ids) => q.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Code + " " + x.Name, ct)).ConfigureAwait(false);
        await Add<MoneyAccount>(MappingScopes.MoneyAccount, (q, ids) => q.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Code + " " + x.Name, ct)).ConfigureAwait(false);
        await Add<ErpPos.Purchases.Domain.ExpenseCategory>(MappingScopes.ExpenseCategory, (q, ids) => q.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct)).ConfigureAwait(false);
        return result;
    }

    private static JournalSummaryDto Summary(Journal j) =>
        new(j.Id, j.Number, (int)j.Kind, j.Date, j.BranchId, j.Description, j.SourceType, j.SourceId, j.Reference, (int)j.Status, j.Total, j.PostedAtUtc);

    private static LedgerAccountDto Dto(LedgerAccount a, IReadOnlyDictionary<Guid, string> names) =>
        new(a.Id, a.Code, names.GetValueOrDefault(a.Id) ?? a.Name, (int)a.Class, a.ParentId, a.Level, a.IsPostable, a.AllowManual, a.IsControl, a.IsActive);
}
