using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Domain;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Accounting.Infrastructure;

/// <summary>
/// Fixed assets (erp-saas Fixed Assets, PHASE-06 module 16). Acquisition posts the cost (Dr 32x / Cr supplier of
/// fixed assets or a bank), a monthly run posts straight-line depreciation (Dr 66x / Cr 38x) in one journal, and a
/// disposal removes the asset (Dr 38x accumulated, Dr money received, Cr 32x cost; the difference is a gain 784 or
/// a loss 684). Every journal goes through the ledger writer, so locked periods and balance checks apply.
/// </summary>
public sealed class FixedAssetService(ErpPosDbContext db, IClock clock, ICurrentActor actor, IDocumentNumbering numbering)
{
    public const string Source = "fixed_asset";
    public const string RunSource = "depreciation_run";
    public const string Series = "fixed_asset";

    // ---- categories and locations --------------------------------------------------------------

    public async Task<IReadOnlyList<AssetCategoryDto>> CategoriesAsync(CancellationToken ct = default)
    {
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, a => $"{a.Code} {a.Name}", ct).ConfigureAwait(false);
        var counts = (await db.Set<FixedAsset>().AsNoTracking().Select(a => a.CategoryId).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        return (await db.Set<AssetCategory>().AsNoTracking().OrderBy(c => c.Code).ToListAsync(ct).ConfigureAwait(false))
            .Select(c => new AssetCategoryDto(c.Id, c.Code, c.Name, c.AssetAccountId, accounts.GetValueOrDefault(c.AssetAccountId) ?? "?", c.AccumulatedAccountId,
                accounts.GetValueOrDefault(c.AccumulatedAccountId) ?? "?", c.DepreciationAccountId, accounts.GetValueOrDefault(c.DepreciationAccountId) ?? "?",
                c.LifeMonths, c.ResidualPct, c.IsActive, counts.GetValueOrDefault(c.Id))).ToList();
    }

    public async Task<AccountingResult> SaveCategoryAsync(Guid? id, SaveAssetCategoryRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Code) || string.IsNullOrWhiteSpace(r.Name) || r.LifeMonths <= 0 || r.ResidualPct is < 0 or >= 100)
        {
            return AccountingResult.Fail("asset.category", "Enter the code, the name and a useful life in months (residual below 100 %).");
        }

        var accounts = await db.Set<LedgerAccount>().AsNoTracking().Where(a => a.Id == r.AssetAccountId || a.Id == r.AccumulatedAccountId || a.Id == r.DepreciationAccountId)
            .ToListAsync(ct).ConfigureAwait(false);
        if (accounts.Count != 3 || accounts.Any(a => !a.IsPostable || !a.IsActive))
        {
            return AccountingResult.Fail("asset.accounts", "Choose three different postable accounts: asset, accumulated depreciation and depreciation expense.");
        }

        var code = r.Code.Trim().ToUpperInvariant();
        if (await db.Set<AssetCategory>().AnyAsync(c => c.Code == code && c.Id != id, ct).ConfigureAwait(false))
        {
            return AccountingResult.Fail("asset.duplicate", $"The category {code} already exists.");
        }

        var c = id is { } existing ? await db.Set<AssetCategory>().FirstOrDefaultAsync(x => x.Id == existing, ct).ConfigureAwait(false) : null;
        if (id is not null && c is null)
        {
            return AccountingResult.Fail("asset.not_found", "Category not found.");
        }

        if (c is null)
        {
            c = new AssetCategory(code, r.Name.Trim(), r.AssetAccountId, r.AccumulatedAccountId, r.DepreciationAccountId, r.LifeMonths);
            db.Add(c);
        }

        (c.Code, c.Name, c.AssetAccountId, c.AccumulatedAccountId, c.DepreciationAccountId, c.LifeMonths, c.ResidualPct, c.IsActive) =
            (code, r.Name.Trim(), r.AssetAccountId, r.AccumulatedAccountId, r.DepreciationAccountId, r.LifeMonths, r.ResidualPct, r.IsActive);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(c.Id);
    }

    public async Task<IReadOnlyList<AssetLocationDto>> LocationsAsync(CancellationToken ct = default) =>
        await db.Set<AssetLocation>().AsNoTracking().OrderBy(l => l.Name).Select(l => new AssetLocationDto(l.Id, l.Name, l.BranchId, l.IsActive))
            .ToListAsync(ct).ConfigureAwait(false);

    public async Task<AccountingResult> SaveLocationAsync(Guid? id, SaveAssetLocationRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Name))
        {
            return AccountingResult.Fail("asset.location", "Enter the location name.");
        }

        var l = id is { } existing ? await db.Set<AssetLocation>().FirstOrDefaultAsync(x => x.Id == existing, ct).ConfigureAwait(false) : null;
        if (l is null)
        {
            l = new AssetLocation(r.Name.Trim());
            db.Add(l);
        }

        (l.Name, l.BranchId, l.IsActive) = (r.Name.Trim(), r.BranchId, r.IsActive);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(l.Id);
    }

    /// <summary>Default categories on a new database (buildings, equipment, vehicles, office / IT), when the accounts exist.</summary>
    public async Task EnsureDefaultsAsync(CancellationToken ct = default)
    {
        if (await db.Set<AssetCategory>().AnyAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        var byCode = await db.Set<LedgerAccount>().AsNoTracking().Where(a => EF.Functions.Like(a.Code, "3%") || EF.Functions.Like(a.Code, "66%"))
            .ToDictionaryAsync(a => a.Code, a => a.Id, ct).ConfigureAwait(false);
        if (!byCode.TryGetValue("382", out var acc) || !byCode.TryGetValue("662", out var dep))
        {
            return;
        }

        foreach (var (code, name, account, months) in new[]
                 {
                     ("EDIF", "Edifícios", "322", 600), ("EQUIP", "Equipamento básico", "323", 96), ("VIAT", "Viaturas", "324", 48),
                     ("ADMIN", "Equipamento administrativo e informático", "325", 48),
                 })
        {
            if (byCode.TryGetValue(account, out var asset))
            {
                db.Add(new AssetCategory(code, name, asset, acc, dep, months));
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    // ---- the register --------------------------------------------------------------------------

    public async Task<IReadOnlyList<AssetDto>> ListAsync(int? status, Guid? categoryId, string? q, CancellationToken ct = default)
    {
        var query = db.Set<FixedAsset>().AsNoTracking();
        if (status is { } s)
        {
            query = query.Where(a => (int)a.Status == s);
        }

        if (categoryId is { } c)
        {
            query = query.Where(a => a.CategoryId == c);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(a => a.Name.Contains(term) || a.Number.Contains(term) || (a.SerialNo != null && a.SerialNo.Contains(term)));
        }

        var assets = await query.OrderBy(a => a.Number).ToListAsync(ct).ConfigureAwait(false);
        return await DtosAsync(assets, ct).ConfigureAwait(false);
    }

    public async Task<AssetDetailDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var a = await db.Set<FixedAsset>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (a is null)
        {
            return null;
        }

        var posted = await db.Set<AssetDepreciation>().AsNoTracking().Where(d => d.AssetId == id).OrderBy(d => d.Period).ToListAsync(ct).ConfigureAwait(false);
        var locations = await db.Set<AssetLocation>().AsNoTracking().ToDictionaryAsync(l => l.Id, l => l.Name, ct).ConfigureAwait(false);
        var events = (await db.Set<AssetEvent>().AsNoTracking().Where(e => e.AssetId == id).OrderByDescending(e => e.Date).ToListAsync(ct).ConfigureAwait(false))
            .Select(e => new AssetEventDto(e.Id, e.Date, (int)e.Kind, e.LocationId is { } l ? locations.GetValueOrDefault(l) : null, e.EmployeeId, e.Cost, e.Note)).ToList();
        return new AssetDetailDto((await DtosAsync([a], ct).ConfigureAwait(false))[0], Schedule(a, posted), events);
    }

    /// <summary>The whole life month by month: posted months as posted, the rest as planned.</summary>
    private static List<AssetScheduleRowDto> Schedule(FixedAsset a, IReadOnlyList<AssetDepreciation> posted)
    {
        var rows = new List<AssetScheduleRowDto>();
        var accumulated = a.OpeningAccumulated;
        var depreciable = a.Cost - a.ResidualValue;
        var postedByPeriod = posted.ToDictionary(p => p.Period, p => p.Amount);
        for (var i = 0; i < a.LifeMonths && accumulated < depreciable; i++)
        {
            var period = a.DepreciationStart.AddMonths(i);
            if (a.DisposedOn is { } d && period > new DateOnly(d.Year, d.Month, 1))
            {
                break;
            }

            var isPosted = postedByPeriod.TryGetValue(period, out var amount);
            if (!isPosted)
            {
                amount = Math.Min(a.MonthlyDepreciation, depreciable - accumulated);
                if (i == a.LifeMonths - 1)
                {
                    amount = depreciable - accumulated; // the last month takes the rounding
                }
            }

            accumulated += amount;
            rows.Add(new AssetScheduleRowDto(period, amount, accumulated, a.Cost - accumulated, isPosted));
        }

        return rows;
    }

    public async Task<AccountingResult> SaveAsync(Guid? id, SaveAssetRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Name) || r.Cost <= 0)
        {
            return AccountingResult.Fail("asset.values", "Enter the asset name and its cost.");
        }

        var category = await db.Set<AssetCategory>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == r.CategoryId && c.IsActive, ct).ConfigureAwait(false);
        if (category is null)
        {
            return AccountingResult.Fail("asset.category", "Choose the asset category.");
        }

        var life = r.LifeMonths > 0 ? r.LifeMonths : category.LifeMonths;
        var residual = r.ResidualValue ?? Math.Round(r.Cost * category.ResidualPct / 100, 2);
        if (residual < 0 || residual >= r.Cost || life <= 0)
        {
            return AccountingResult.Fail("asset.residual", "The residual value must be below the cost, and the life above zero.");
        }

        FixedAsset? a;
        if (id is { } existing)
        {
            a = await db.Set<FixedAsset>().FirstOrDefaultAsync(x => x.Id == existing, ct).ConfigureAwait(false);
            if (a is not { Status: AssetStatus.Draft })
            {
                return AccountingResult.Fail("asset.state", "Only an asset not yet acquired can be changed (move or dispose it instead).");
            }
        }
        else
        {
            a = new FixedAsset(await numbering.NextAsync(Series, r.AcquiredOn, null, ct).ConfigureAwait(false), r.Name.Trim(), category.Id);
            db.Add(a);
        }

        (a.Name, a.CategoryId, a.SerialNo, a.LocationId, a.EmployeeId, a.BranchId, a.AcquiredOn, a.Cost, a.ResidualValue, a.LifeMonths, a.Note) =
            (r.Name.Trim(), category.Id, Clean(r.SerialNo), r.LocationId, r.EmployeeId, r.BranchId, r.AcquiredOn, Math.Round(r.Cost, 2), residual, life, Clean(r.Note));
        a.DepreciationStart = new DateOnly(r.AcquiredOn.Year, r.AcquiredOn.Month, 1).AddMonths(1);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(a.Id, a.Number);
    }

    /// <summary>Capitalizes the asset: Dr asset account / Cr supplier of fixed assets (or the account given).</summary>
    public async Task<AccountingResult> AcquireAsync(Guid id, AcquireAssetRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var a = await db.Set<FixedAsset>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (a is not { Status: AssetStatus.Draft })
        {
            return AccountingResult.Fail("asset.state", "This asset is already acquired.");
        }

        var category = await db.Set<AssetCategory>().AsNoTracking().FirstAsync(c => c.Id == a.CategoryId, ct).ConfigureAwait(false);
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);
        var credit = r.CreditAccountId ?? accounts.Values.FirstOrDefault(x => x.Code == "426")?.Id;
        if (credit is not { } creditId || !accounts.TryGetValue(creditId, out var creditAccount) || !creditAccount.IsPostable)
        {
            return AccountingResult.Fail("asset.credit", "Choose what pays for the asset (supplier of fixed assets, bank or cash).");
        }

        var draft = new JournalDraft(JournalKind.General, a.AcquiredOn, $"{a.Number} {a.Name}", Source, a.Id) { Reference = a.Number, BranchId = a.BranchId };
        draft.Pair(category.AssetAccountId, creditId, a.Cost, new DraftLine(Guid.Empty, 0) { BranchId = a.BranchId, Description = a.Name });
        var written = await LedgerWriter.AddAsync(db, [draft], accounts, clock.UtcNow.UtcDateTime, actor.UserId, ct).ConfigureAwait(false);
        (a.Status, a.CreditAccountId, a.AcquisitionJournalId) = (AssetStatus.Active, creditId, written[0].Id);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(a.Id, written[0].Number);
    }

    /// <summary>
    /// Brings in existing assets (erp-saas Import Assets): each becomes an active asset with its depreciation to date,
    /// and one opening journal posts them (Dr 32x cost / Cr 38x accumulated / Cr 591 opening balances for the book value).
    /// Depreciation goes on from the month after the import date over the months left. Bad rows are reported, not imported.
    /// </summary>
    public async Task<ImportAssetsResultDto> ImportAsync(ImportAssetsRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var categories = await db.Set<AssetCategory>().AsNoTracking().Where(c => c.IsActive).ToDictionaryAsync(c => c.Code, StringComparer.OrdinalIgnoreCase, ct)
            .ConfigureAwait(false);
        var locations = await db.Set<AssetLocation>().ToListAsync(ct).ConfigureAwait(false);
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);
        var opening = accounts.Values.FirstOrDefault(x => x.Code == "591");
        if (opening is null)
        {
            return new ImportAssetsResultDto(0, ["Account 591 (opening balances) is missing."]);
        }

        var errors = new List<string>();
        var batchId = Ids.New();
        var draft = new JournalDraft(JournalKind.Opening, r.AsOf, "Activos fixos – saldos de abertura", Source, batchId);
        var start = new DateOnly(r.AsOf.Year, r.AsOf.Month, 1).AddMonths(1);
        var imported = 0;
        for (var i = 0; i < r.Rows.Count; i++)
        {
            var row = r.Rows[i];
            var line = $"#{i + 1} {row.Name}";
            if (string.IsNullOrWhiteSpace(row.Name) || row.Cost <= 0 || row.Residual < 0 || row.Accumulated < 0 || row.Accumulated + row.Residual > row.Cost || row.MonthsLeft < 0
                || row.AcquiredOn > r.AsOf)
            {
                errors.Add($"{line}: name, cost, residual, depreciation done (≤ cost − residual), months left and an acquisition date up to the import date are needed.");
                continue;
            }

            if (!categories.TryGetValue(row.CategoryCode.Trim(), out var category))
            {
                errors.Add($"{line}: unknown category {row.CategoryCode}.");
                continue;
            }

            Guid? locationId = null;
            if (!string.IsNullOrWhiteSpace(row.Location))
            {
                var location = locations.FirstOrDefault(l => string.Equals(l.Name, row.Location.Trim(), StringComparison.OrdinalIgnoreCase));
                if (location is null)
                {
                    location = new AssetLocation(row.Location.Trim());
                    db.Add(location);
                    locations.Add(location);
                }

                locationId = location.Id;
            }

            var asset = new FixedAsset(await numbering.NextAsync(Series, r.AsOf, null, ct).ConfigureAwait(false), row.Name.Trim(), category.Id)
            {
                SerialNo = Clean(row.SerialNo),
                LocationId = locationId,
                AcquiredOn = row.AcquiredOn,
                Cost = Math.Round(row.Cost, 2),
                ResidualValue = Math.Round(row.Residual, 2),
                OpeningAccumulated = Math.Round(row.Accumulated, 2),
                Accumulated = Math.Round(row.Accumulated, 2),
                LifeMonths = Math.Max(row.MonthsLeft, 1),
                DepreciationStart = start,
                Status = AssetStatus.Active,
                CreditAccountId = opening.Id,
                AcquisitionJournalId = null,
                Note = "Importado",
            };
            db.Add(asset);
            var template = new DraftLine(Guid.Empty, 0) { Description = $"{asset.Number} {asset.Name}" };
            draft.Add(template with { AccountId = category.AssetAccountId, Amount = asset.Cost });
            draft.Add(template with { AccountId = category.AccumulatedAccountId, Amount = -asset.Accumulated });
            draft.Add(template with { AccountId = opening.Id, Amount = -(asset.Cost - asset.Accumulated) });
            imported++;
        }

        if (imported == 0)
        {
            return new ImportAssetsResultDto(0, errors);
        }

        var written = await LedgerWriter.AddAsync(db, [draft], accounts, clock.UtcNow.UtcDateTime, actor.UserId, ct).ConfigureAwait(false);
        foreach (var e in db.ChangeTracker.Entries<FixedAsset>().Where(x => x.State == EntityState.Added))
        {
            e.Entity.AcquisitionJournalId = written[0].Id;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new ImportAssetsResultDto(imported, errors);
    }

    // ---- depreciation --------------------------------------------------------------------------

    public async Task<IReadOnlyList<DepreciationRunDto>> RunsAsync(CancellationToken ct = default)
    {
        var runs = await db.Set<DepreciationRun>().AsNoTracking().OrderByDescending(r => r.Period).ToListAsync(ct).ConfigureAwait(false);
        var journalIds = runs.Where(r => r.JournalId != null).Select(r => r.JournalId!.Value).ToList();
        var numbers = await db.Set<Journal>().AsNoTracking().Where(j => journalIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id, j => j.Number, ct).ConfigureAwait(false);
        return runs.Select(r => new DepreciationRunDto(r.Id, r.Period, r.AssetCount, r.Total, r.JournalId is { } j ? numbers.GetValueOrDefault(j) : null)).ToList();
    }

    /// <summary>
    /// Depreciates one month: every active asset whose depreciation has started and is not finished. One journal
    /// (Dr depreciation / Cr accumulated per category). A month runs once; months must run in order per asset.
    /// </summary>
    public async Task<AccountingResult> RunAsync(DepreciationRunRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var period = new DateOnly(r.Period.Year, r.Period.Month, 1);
        if (await db.Set<DepreciationRun>().AnyAsync(x => x.Period == period, ct).ConfigureAwait(false))
        {
            return AccountingResult.Fail("asset.run_done", $"{period:MM/yyyy} is already depreciated.");
        }

        var assets = await db.Set<FixedAsset>().Where(a => a.Status == AssetStatus.Active && a.DepreciationStart <= period && a.Accumulated < a.Cost - a.ResidualValue)
            .ToListAsync(ct).ConfigureAwait(false);
        var ids = assets.Select(a => a.Id).ToList();
        var lastPosted = (await db.Set<AssetDepreciation>().AsNoTracking().Where(d => ids.Contains(d.AssetId)).Select(d => new { d.AssetId, d.Period })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(d => d.AssetId).ToDictionary(g => g.Key, g => g.Max(x => x.Period));
        var late = assets.FirstOrDefault(a => (lastPosted.TryGetValue(a.Id, out var last) ? last.AddMonths(1) : a.DepreciationStart) < period);
        if (late is not null)
        {
            var due = lastPosted.TryGetValue(late.Id, out var l) ? l.AddMonths(1) : late.DepreciationStart;
            return AccountingResult.Fail("asset.run_order", $"Run {due:MM/yyyy} first ({late.Number} has not been depreciated for it).");
        }

        var categories = await db.Set<AssetCategory>().AsNoTracking().ToDictionaryAsync(c => c.Id, ct).ConfigureAwait(false);
        var run = new DepreciationRun(period);
        var draft = new JournalDraft(JournalKind.General, period.AddMonths(1).AddDays(-1), $"Amortizações {period:MM/yyyy}", RunSource, run.Id) { Reference = $"{period:yyyy-MM}" };
        foreach (var a in assets)
        {
            var depreciable = a.Cost - a.ResidualValue;
            var monthIndex = ((period.Year - a.DepreciationStart.Year) * 12) + period.Month - a.DepreciationStart.Month;
            var amount = monthIndex >= a.LifeMonths - 1 ? depreciable - a.Accumulated : Math.Min(a.MonthlyDepreciation, depreciable - a.Accumulated);
            if (amount <= 0)
            {
                continue;
            }

            var c = categories[a.CategoryId];
            draft.Pair(c.DepreciationAccountId, c.AccumulatedAccountId, amount, new DraftLine(Guid.Empty, 0) { BranchId = a.BranchId, Description = $"{a.Number} {a.Name}" });
            db.Add(new AssetDepreciation(a.Id, run.Id, period, amount));
            a.Accumulated += amount;
            run.Total += amount;
            run.AssetCount++;
        }

        if (run.AssetCount == 0)
        {
            return AccountingResult.Fail("asset.run_empty", $"No asset to depreciate in {period:MM/yyyy}.");
        }
        db.Add(run);

        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);
        var written = await LedgerWriter.AddAsync(db, [draft], accounts, clock.UtcNow.UtcDateTime, actor.UserId, ct).ConfigureAwait(false);
        run.JournalId = written[0].Id;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(run.Id, written[0].Number);
    }

    // ---- moves and disposal --------------------------------------------------------------------

    /// <summary>Transfer / assign (location, employee), maintenance (with its cost) or a physical verification.</summary>
    public async Task<AccountingResult> AddEventAsync(Guid id, AssetEventRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var a = await db.Set<FixedAsset>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (a is null or { Status: AssetStatus.Disposed } || r.Kind is < 0 or > 2)
        {
            return AccountingResult.Fail("asset.state", "This asset can't be changed.");
        }

        var kind = (AssetEventKind)r.Kind;
        if (kind == AssetEventKind.Transfer)
        {
            if (r.LocationId is null && r.EmployeeId is null)
            {
                return AccountingResult.Fail("asset.transfer", "Choose the new location or the employee.");
            }

            (a.LocationId, a.EmployeeId) = (r.LocationId ?? a.LocationId, r.EmployeeId ?? a.EmployeeId);
        }

        var e = new AssetEvent(a.Id, r.Date, kind) { LocationId = r.LocationId, EmployeeId = r.EmployeeId, Cost = Math.Max(0, r.Cost), Note = Clean(r.Note) };
        db.Add(e);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(e.Id);
    }

    /// <summary>Sells or writes off the asset: Dr accumulated + money received, Cr cost; the difference is a gain or a loss.</summary>
    public async Task<AccountingResult> DisposeAsync(Guid id, DisposeAssetRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var a = await db.Set<FixedAsset>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (a is not { Status: AssetStatus.Active })
        {
            return AccountingResult.Fail("asset.state", "Only an acquired asset can be disposed.");
        }

        if (r.Amount < 0 || (r.Amount > 0 && r.ReceiveAccountId is null) || r.Date < a.AcquiredOn)
        {
            return AccountingResult.Fail("asset.disposal", "Enter the amount received and where it went (or 0 for a write-off), on or after the acquisition.");
        }

        var category = await db.Set<AssetCategory>().AsNoTracking().FirstAsync(c => c.Id == a.CategoryId, ct).ConfigureAwait(false);
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);
        var gainAccount = accounts.Values.FirstOrDefault(x => x.Code == "784")?.Id;
        var lossAccount = accounts.Values.FirstOrDefault(x => x.Code == "684")?.Id;
        var result = r.Amount - a.BookValue;
        if ((result > 0 && gainAccount is null) || (result < 0 && lossAccount is null))
        {
            return AccountingResult.Fail("asset.accounts", "Accounts 784 (gain) and 684 (loss) on disposal are needed.");
        }

        var template = new DraftLine(Guid.Empty, 0) { BranchId = a.BranchId, Description = $"{a.Number} {a.Name}" };
        var draft = new JournalDraft(JournalKind.General, r.Date, $"Alienação {a.Number} {a.Name}", Source, a.Id) { Reference = a.Number, BranchId = a.BranchId };
        draft.Add(template with { AccountId = category.AccumulatedAccountId, Amount = a.Accumulated });
        if (r.Amount > 0)
        {
            draft.Add(template with { AccountId = r.ReceiveAccountId!.Value, Amount = Math.Round(r.Amount, 2) });
        }

        draft.Add(template with { AccountId = category.AssetAccountId, Amount = -a.Cost });
        if (result != 0)
        {
            draft.Add(template with { AccountId = result > 0 ? gainAccount!.Value : lossAccount!.Value, Amount = -Math.Round(result, 2) });
        }

        var written = await LedgerWriter.AddAsync(db, [draft], accounts, clock.UtcNow.UtcDateTime, actor.UserId, ct).ConfigureAwait(false);
        (a.Status, a.DisposedOn, a.DisposalAmount, a.DisposalJournalId) = (AssetStatus.Disposed, r.Date, Math.Round(r.Amount, 2), written[0].Id);
        if (!string.IsNullOrWhiteSpace(r.Note))
        {
            a.Note = string.IsNullOrEmpty(a.Note) ? r.Note.Trim() : $"{a.Note}\n{r.Note.Trim()}";
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(a.Id, written[0].Number);
    }

    private async Task<List<AssetDto>> DtosAsync(IReadOnlyList<FixedAsset> assets, CancellationToken ct)
    {
        var categories = await db.Set<AssetCategory>().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct).ConfigureAwait(false);
        var locations = await db.Set<AssetLocation>().AsNoTracking().ToDictionaryAsync(l => l.Id, l => l.Name, ct).ConfigureAwait(false);
        return assets.Select(a => new AssetDto(a.Id, a.Number, a.Name, a.CategoryId, categories.GetValueOrDefault(a.CategoryId) ?? "?", a.SerialNo, a.LocationId,
            a.LocationId is { } l ? locations.GetValueOrDefault(l) : null, a.EmployeeId, a.BranchId, a.AcquiredOn, a.Cost, a.ResidualValue, a.LifeMonths,
            a.MonthlyDepreciation, a.Accumulated, a.BookValue, (int)a.Status, a.DisposedOn, a.DisposalAmount, a.Note)).ToList();
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
