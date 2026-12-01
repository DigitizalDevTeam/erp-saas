using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Domain;
using ErpPos.Platform.Data;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Accounting.Infrastructure;

/// <summary>
/// Cost centres (erp-saas Cost Centres, PHASE-06 module 14): the centres, their yearly budgets (submitted, approved
/// by someone else), allocation templates that spread a shared account to centres by percentage each month (one
/// journal per run), and the report of income, expense, result and budget per centre.
/// </summary>
public sealed class CostCentreService(ErpPosDbContext db, IClock clock, ICurrentActor actor)
{
    public const string AllocationSource = "cost_allocation";

    // ---- centres --------------------------------------------------------------------------------

    public async Task<IReadOnlyList<CostCentreDto>> CentresAsync(CancellationToken ct = default) =>
        await db.Set<CostCentre>().AsNoTracking().OrderBy(c => c.Code)
            .Select(c => new CostCentreDto(c.Id, c.Code, c.Name, c.ParentId, c.BranchId, c.ManagerUserId, c.IsActive)).ToListAsync(ct).ConfigureAwait(false);

    public async Task<AccountingResult> SaveCentreAsync(Guid? id, SaveCostCentreRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Code) || string.IsNullOrWhiteSpace(r.Name))
        {
            return AccountingResult.Fail("cc.values", "Enter the code and the name.");
        }

        var code = r.Code.Trim().ToUpperInvariant();
        if (await db.Set<CostCentre>().AnyAsync(c => c.Code == code && c.Id != id, ct).ConfigureAwait(false))
        {
            return AccountingResult.Fail("cc.duplicate", $"The cost centre {code} already exists.");
        }

        if (r.ParentId is { } p && (p == id || !await db.Set<CostCentre>().AnyAsync(c => c.Id == p, ct).ConfigureAwait(false)))
        {
            return AccountingResult.Fail("cc.parent", "Choose another parent.");
        }

        var c = id is { } existing ? await db.Set<CostCentre>().FirstOrDefaultAsync(x => x.Id == existing, ct).ConfigureAwait(false) : null;
        if (id is not null && c is null)
        {
            return AccountingResult.Fail("cc.not_found", "Cost centre not found.");
        }

        if (c is null)
        {
            c = new CostCentre(code, r.Name.Trim());
            db.Add(c);
        }

        (c.Code, c.Name, c.ParentId, c.BranchId, c.ManagerUserId, c.IsActive) = (code, r.Name.Trim(), r.ParentId, r.BranchId, r.ManagerUserId, r.IsActive);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(c.Id);
    }

    // ---- budgets --------------------------------------------------------------------------------

    public async Task<CostBudgetDto?> BudgetAsync(Guid centreId, int year, CancellationToken ct = default)
    {
        if (!await db.Set<CostCentre>().AnyAsync(c => c.Id == centreId, ct).ConfigureAwait(false))
        {
            return null;
        }

        var budget = await db.Set<CostCentreBudget>().AsNoTracking().FirstOrDefaultAsync(b => b.CostCentreId == centreId && b.Year == year, ct).ConfigureAwait(false);
        var lines = budget is null ? [] : await db.Set<CostCentreBudgetLine>().AsNoTracking().Where(l => l.BudgetId == budget.Id).ToListAsync(ct).ConfigureAwait(false);
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, ct).ConfigureAwait(false);
        var start = new DateOnly(year, 1, 1);
        var end = new DateOnly(year, 12, 31);
        var posted = await db.Set<JournalLine>().AsNoTracking().Where(l => l.CostCentreId == centreId && l.Date >= start && l.Date <= end)
            .Select(l => new { l.AccountId, l.Date, l.Debit, l.Credit }).ToListAsync(ct).ConfigureAwait(false);
        var accountIds = lines.Select(l => l.AccountId).Union(posted.Select(p => p.AccountId)).Distinct()
            .Where(a => accounts.TryGetValue(a, out var acc) && acc.Class is AccountClass.Expense or AccountClass.Income).ToList();
        var rows = accountIds.Select(a =>
        {
            var acc = accounts[a];
            var sign = acc.Class == AccountClass.Income ? -1 : 1;
            var months = Enumerable.Range(1, 12).Select(m => lines.Where(l => l.AccountId == a && l.Month == m).Sum(l => l.Amount)).ToList();
            var actual = Enumerable.Range(1, 12).Select(m => sign * posted.Where(p => p.AccountId == a && p.Date.Month == m).Sum(p => p.Debit - p.Credit)).ToList();
            return new CostBudgetLineDto(a, $"{acc.Code} {acc.Name}", months, actual, months.Sum(), actual.Sum());
        }).OrderBy(l => l.Account, StringComparer.Ordinal).ToList();
        return new CostBudgetDto(centreId, year, (int)(budget?.Status ?? CostBudgetStatus.Draft), budget?.Note, rows);
    }

    public async Task<AccountingResult> SaveBudgetAsync(Guid centreId, SaveCostBudgetRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Lines.Any(l => l.Months.Count != 12))
        {
            return AccountingResult.Fail("cc.budget", "Each budget line has 12 months.");
        }

        var ids = r.Lines.Select(l => l.AccountId).Distinct().ToList();
        if (await db.Set<LedgerAccount>().CountAsync(a => ids.Contains(a.Id) && a.IsPostable && (a.Class == AccountClass.Expense || a.Class == AccountClass.Income), ct)
                .ConfigureAwait(false) != ids.Count)
        {
            return AccountingResult.Fail("cc.accounts", "Budget lines are for postable income or expense accounts.");
        }

        var budget = await db.Set<CostCentreBudget>().FirstOrDefaultAsync(b => b.CostCentreId == centreId && b.Year == r.Year, ct).ConfigureAwait(false);
        if (budget is { Status: CostBudgetStatus.Submitted or CostBudgetStatus.Approved })
        {
            return AccountingResult.Fail("cc.budget_state", "A submitted or approved budget can't be changed.");
        }

        if (budget is null)
        {
            budget = new CostCentreBudget(centreId, r.Year);
            db.Add(budget);
        }
        else
        {
            db.RemoveRange(await db.Set<CostCentreBudgetLine>().Where(l => l.BudgetId == budget.Id).ToListAsync(ct).ConfigureAwait(false));
        }

        budget.Status = CostBudgetStatus.Draft;
        foreach (var line in r.Lines)
        {
            for (var m = 0; m < 12; m++)
            {
                if (line.Months[m] != 0)
                {
                    db.Add(new CostCentreBudgetLine(budget.Id, line.AccountId, m + 1, Math.Round(line.Months[m], 2)));
                }
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(budget.Id);
    }

    public async Task<AccountingResult> SubmitBudgetAsync(Guid centreId, int year, CancellationToken ct = default)
    {
        var budget = await db.Set<CostCentreBudget>().FirstOrDefaultAsync(b => b.CostCentreId == centreId && b.Year == year, ct).ConfigureAwait(false);
        if (budget is not { Status: CostBudgetStatus.Draft or CostBudgetStatus.Rejected })
        {
            return AccountingResult.Fail("cc.budget_state", "Save the budget first; a submitted or approved budget can't be submitted again.");
        }

        (budget.Status, budget.SubmittedBy) = (CostBudgetStatus.Submitted, actor.UserId);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(budget.Id);
    }

    public async Task<AccountingResult> DecideBudgetAsync(Guid centreId, CostBudgetDecisionRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var budget = await db.Set<CostCentreBudget>().FirstOrDefaultAsync(b => b.CostCentreId == centreId && b.Year == r.Year, ct).ConfigureAwait(false);
        if (budget is not { Status: CostBudgetStatus.Submitted })
        {
            return AccountingResult.Fail("cc.budget_state", "Only a submitted budget can be approved or rejected.");
        }

        if (budget.SubmittedBy is { } who && who == actor.UserId)
        {
            return AccountingResult.Fail("cc.budget_self", "You can't approve or reject a budget you submitted.");
        }

        if (!r.Approve && string.IsNullOrWhiteSpace(r.Note))
        {
            return AccountingResult.Fail("cc.budget_note", "Say why the budget is rejected.");
        }

        (budget.Status, budget.DecidedBy, budget.DecidedAtUtc, budget.Note) =
            (r.Approve ? CostBudgetStatus.Approved : CostBudgetStatus.Rejected, actor.UserId, clock.UtcNow.UtcDateTime, r.Note?.Trim());
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(budget.Id);
    }

    // ---- allocations ----------------------------------------------------------------------------

    public async Task<IReadOnlyList<AllocationTemplateDto>> TemplatesAsync(CancellationToken ct = default)
    {
        var templates = await db.Set<AllocationTemplate>().AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct).ConfigureAwait(false);
        var lines = (await db.Set<AllocationTemplateLine>().AsNoTracking().ToListAsync(ct).ConfigureAwait(false)).ToLookup(l => l.TemplateId);
        var runs = (await db.Set<AllocationRun>().AsNoTracking().Select(r => new { r.TemplateId, r.Period }).ToListAsync(ct).ConfigureAwait(false)).ToLookup(r => r.TemplateId);
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, a => $"{a.Code} {a.Name}", ct).ConfigureAwait(false);
        return templates.Select(t => new AllocationTemplateDto(t.Id, t.Name, t.AccountId, accounts.GetValueOrDefault(t.AccountId) ?? "?", t.SourceCostCentreId, t.IsActive,
            lines[t.Id].Select(l => new AllocationTargetInput(l.CostCentreId, l.Percent)).ToList(), runs[t.Id].Select(r => r.Period).OrderDescending().ToList())).ToList();
    }

    public async Task<AccountingResult> SaveTemplateAsync(Guid? id, SaveAllocationTemplateRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Name) || r.Targets.Count == 0 || r.Targets.Any(t => t.Percent <= 0) || r.Targets.Sum(t => t.Percent) != 100
            || r.Targets.Select(t => t.CostCentreId).Distinct().Count() != r.Targets.Count || r.Targets.Any(t => t.CostCentreId == r.SourceCostCentreId))
        {
            return AccountingResult.Fail("cc.template", "Name the template and give different target cost centres (not the source) whose percentages add up to 100.");
        }

        var account = await db.Set<LedgerAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == r.AccountId, ct).ConfigureAwait(false);
        if (account is not { IsPostable: true, Class: AccountClass.Expense or AccountClass.Income })
        {
            return AccountingResult.Fail("cc.template_account", "Choose a postable income or expense account.");
        }

        var t = id is { } existing ? await db.Set<AllocationTemplate>().FirstOrDefaultAsync(x => x.Id == existing, ct).ConfigureAwait(false) : null;
        if (t is null)
        {
            t = new AllocationTemplate(r.Name.Trim(), r.AccountId);
            db.Add(t);
        }
        else
        {
            db.RemoveRange(await db.Set<AllocationTemplateLine>().Where(l => l.TemplateId == t.Id).ToListAsync(ct).ConfigureAwait(false));
        }

        (t.Name, t.AccountId, t.SourceCostCentreId, t.IsActive) = (r.Name.Trim(), r.AccountId, r.SourceCostCentreId, r.IsActive);
        db.AddRange(r.Targets.Select(x => new AllocationTemplateLine(t.Id, x.CostCentreId, x.Percent)));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(t.Id);
    }

    /// <summary>
    /// Spreads the month's balance of the template's account (in the source cost centre, or untagged) to the target
    /// centres: Dr account per target, Cr account at the source. The last target takes the rounding. Once a month.
    /// </summary>
    public async Task<AccountingResult> RunAsync(Guid templateId, RunAllocationRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var t = await db.Set<AllocationTemplate>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == templateId && x.IsActive, ct).ConfigureAwait(false);
        if (t is null)
        {
            return AccountingResult.Fail("cc.not_found", "Template not found or not active.");
        }

        var period = new DateOnly(r.Period.Year, r.Period.Month, 1);
        if (await db.Set<AllocationRun>().AnyAsync(x => x.TemplateId == templateId && x.Period == period, ct).ConfigureAwait(false))
        {
            return AccountingResult.Fail("cc.run_done", $"{period:MM/yyyy} is already allocated with this template.");
        }

        var end = period.AddMonths(1).AddDays(-1);
        var balance = (await db.Set<JournalLine>().AsNoTracking()
                .Where(l => l.AccountId == t.AccountId && l.CostCentreId == t.SourceCostCentreId && l.Date >= period && l.Date <= end)
                .Select(l => new { l.Debit, l.Credit }).ToListAsync(ct).ConfigureAwait(false))
            .Sum(l => l.Debit - l.Credit);
        if (balance == 0)
        {
            return AccountingResult.Fail("cc.run_empty", $"Nothing to allocate in {period:MM/yyyy}.");
        }

        var targets = await db.Set<AllocationTemplateLine>().AsNoTracking().Where(l => l.TemplateId == templateId).OrderBy(l => l.Percent).ToListAsync(ct).ConfigureAwait(false);
        var run = new AllocationRun(templateId, period, balance);
        var draft = new JournalDraft(JournalKind.General, end, $"{t.Name} {period:MM/yyyy}", AllocationSource, run.Id) { Reference = t.Name };
        var left = balance;
        for (var i = 0; i < targets.Count; i++)
        {
            var share = i == targets.Count - 1 ? left : Math.Round(balance * targets[i].Percent / 100, 2);
            left -= share;
            draft.Add(new DraftLine(t.AccountId, share) { CostCentreId = targets[i].CostCentreId, Description = t.Name });
        }

        draft.Add(new DraftLine(t.AccountId, -balance) { CostCentreId = t.SourceCostCentreId, Description = t.Name });
        var accounts = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, ct).ConfigureAwait(false);
        var written = await LedgerWriter.AddAsync(db, [draft], accounts, clock.UtcNow.UtcDateTime, actor.UserId, ct).ConfigureAwait(false);
        run.JournalId = written[0].Id;
        db.Add(run);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return AccountingResult.Ok(run.Id, written[0].Number);
    }

    // ---- report ---------------------------------------------------------------------------------

    /// <summary>Income, expense, result per cost centre (and the untagged rest), with the approved budget for the months covered.</summary>
    public async Task<IReadOnlyList<CostCentreReportRowDto>> ReportAsync(DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        var classes = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Class, ct).ConfigureAwait(false);
        var lines = (await db.Set<JournalLine>().AsNoTracking().Where(l => l.Date >= start && l.Date <= end)
                .Select(l => new { l.CostCentreId, l.AccountId, l.Debit, l.Credit }).ToListAsync(ct).ConfigureAwait(false))
            .Where(l => classes.TryGetValue(l.AccountId, out var c) && c is AccountClass.Expense or AccountClass.Income).ToList();
        var centres = await db.Set<CostCentre>().AsNoTracking().OrderBy(c => c.Code).ToListAsync(ct).ConfigureAwait(false);
        var budgets = await (from b in db.Set<CostCentreBudget>().AsNoTracking()
                             join l in db.Set<CostCentreBudgetLine>().AsNoTracking() on b.Id equals l.BudgetId
                             where b.Status == CostBudgetStatus.Approved && b.Year >= start.Year && b.Year <= end.Year
                             select new { b.CostCentreId, b.Year, l.Month, l.AccountId, l.Amount }).ToListAsync(ct).ConfigureAwait(false);
        var inRange = budgets.Where(b => new DateOnly(b.Year, b.Month, 1) >= new DateOnly(start.Year, start.Month, 1) && new DateOnly(b.Year, b.Month, 1) <= end).ToList();

        CostCentreReportRowDto Row(Guid? id, string code, string name)
        {
            var mine = lines.Where(l => l.CostCentreId == id).ToList();
            var income = -mine.Where(l => classes[l.AccountId] == AccountClass.Income).Sum(l => l.Debit - l.Credit);
            var expense = mine.Where(l => classes[l.AccountId] == AccountClass.Expense).Sum(l => l.Debit - l.Credit);
            // Budget as a result: budgeted income minus budgeted expense.
            var budget = inRange.Where(b => b.CostCentreId == id)
                .Sum(b => classes.GetValueOrDefault(b.AccountId) == AccountClass.Income ? b.Amount : -b.Amount);
            return new CostCentreReportRowDto(id, code, name, income, expense, income - expense, budget, income - expense - budget);
        }

        var rows = centres.Select(c => Row(c.Id, c.Code, c.Name)).ToList();
        var untagged = Row(null, "—", "—");
        if (untagged.Income != 0 || untagged.Expense != 0)
        {
            rows.Add(untagged);
        }

        return rows;
    }
}
