using ErpPos.Platform.Data;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Domain;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Infrastructure;

/// <summary>Display names of users (resolved by the API layer from the Identity module).</summary>
public delegate Task<IReadOnlyDictionary<Guid, string>> UserNames(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

/// <summary>
/// Till shifts on the POS (erp-saas <c>PosShiftController</c>, PLAN decision 15: one shift per till,
/// other cashiers join it): open with a float, cash in / drop / expense, X report, counted close (Z),
/// and the branch day close. The money itself lives in Treasury (a shift is a cash session).
/// </summary>
public sealed class ShiftService(ErpPosDbContext db, SalesSetupService setup, ITreasuryGateway treasury, IBranchDirectory branches, IClock clock)
{
    private DateOnly Today => DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

    public async Task<ShiftStateDto?> StateAsync(UserNames names, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        var till = await setup.CurrentTillAsync(ct).ConfigureAwait(false);
        if (till is null)
        {
            return null;
        }

        var shift = await treasury.OpenSessionAsync(till.Id, ct).ConfigureAwait(false);
        var openedBy = shift?.OpenedBy is { } u ? (await names([u], ct).ConfigureAwait(false)).GetValueOrDefault(u) : null;
        return new ShiftStateDto(shift, till.Name, till.BranchId, await treasury.DrawerBalanceAsync(till.Id, ct).ConfigureAwait(false),
            await treasury.IsDayClosedAsync(till.BranchId, Today, ct).ConfigureAwait(false), openedBy);
    }

    public async Task<TreasuryResult> OpenAsync(OpenShiftRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var till = await setup.CurrentTillAsync(ct).ConfigureAwait(false);
        return till is not { IsActive: true }
            ? TreasuryResult.Fail("pos.till", "This PC isn't an active till.")
            : await treasury.StartSessionAsync(till.Id, till.BranchId, till.Name, r.OpeningFloat, Today, ct).ConfigureAwait(false);
    }

    public async Task<TreasuryResult> CashAsync(CashMoveRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var till = await setup.CurrentTillAsync(ct).ConfigureAwait(false);
        var shift = till is null ? null : await treasury.OpenSessionAsync(till.Id, ct).ConfigureAwait(false);
        if (shift is null)
        {
            return TreasuryResult.Fail("pos.no_shift", "Open the shift on this till first.");
        }

        return !Enum.IsDefined(typeof(CashMoveKind), r.Kind)
            ? TreasuryResult.Fail("cash.kind", "Unknown cash movement.")
            : await treasury.CashMoveAsync(shift.Id, (CashMoveKind)r.Kind, r.Amount, r.AccountId, r.Category, r.Note, ct).ConfigureAwait(false);
    }

    public Task<TreasuryResult> CloseAsync(Guid shiftId, CloseShiftRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        return treasury.CloseSessionAsync(shiftId, r.CountedCash, r.Note, r.CountDetail, ct);
    }

    /// <summary>X (open) or Z (closed) report of one shift.</summary>
    public async Task<ShiftReportDto?> ReportAsync(Guid shiftId, UserNames names, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        var shift = await treasury.SessionAsync(shiftId, ct).ConfigureAwait(false);
        var cash = shift is null ? null : await treasury.SummaryAsync(shiftId, ct).ConfigureAwait(false);
        if (shift is null || cash is null)
        {
            return null;
        }

        var sales = await db.Set<PosSale>().AsNoTracking().Where(s => s.ShiftId == shiftId).ToListAsync(ct).ConfigureAwait(false);
        var ids = sales.Where(s => s.Status == PosSaleStatus.Completed).Select(s => s.Id).ToList();
        var payments = await db.Set<PosPayment>().AsNoTracking().Where(p => ids.Contains(p.SaleId)).ToListAsync(ct).ConfigureAwait(false);
        var lineDiscounts = await db.Set<PosSaleLine>().AsNoTracking().Where(l => ids.Contains(l.SaleId)).SumAsync(l => l.Discount, ct).ConfigureAwait(false);
        var methods = await db.Set<PaymentMethod>().AsNoTracking().ToDictionaryAsync(m => m.Id, ct).ConfigureAwait(false);
        var till = shift.TillId is { } tid ? await db.Set<Till>().AsNoTracking().Where(t => t.Id == tid).Select(t => t.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false) : null;
        var who = await names(new[] { shift.OpenedBy, shift.ClosedBy }.OfType<Guid>().Distinct().ToList(), ct).ConfigureAwait(false);

        var done = sales.Where(s => s.Status == PosSaleStatus.Completed).ToList();
        var sold = done.Where(s => s.DocumentType is PosDocumentType.CashSale or PosDocumentType.CreditSale).ToList();
        var returns = done.Where(s => s.DocumentType == PosDocumentType.Return).ToList();
        var voided = sales.Where(s => s.Status == PosSaleStatus.Voided).ToList();
        var returnIds = returns.Select(s => s.Id).ToHashSet();
        var byMethod = payments.GroupBy(p => p.PaymentMethodId).Select(g =>
        {
            var m = methods.GetValueOrDefault(g.Key);
            return new MethodTotal(g.Key, m?.Name ?? "?", (int)(m?.Kind ?? PaymentKind.Cash),
                g.Sum(p => returnIds.Contains(p.SaleId) ? -p.Amount : p.Amount), g.Count());
        }).OrderBy(x => methods.GetValueOrDefault(x.MethodId)?.Sort ?? 99).ToList();

        return new ShiftReportDto(shift, till ?? "—", shift.OpenedBy is { } o ? who.GetValueOrDefault(o) : null, shift.ClosedBy is { } c ? who.GetValueOrDefault(c) : null,
            sold.Count, sold.Sum(s => s.Total), sold.Where(s => s.DocumentType == PosDocumentType.CreditSale).Sum(s => s.Total),
            done.Where(s => s.DocumentType == PosDocumentType.Internal).Sum(s => s.CostTotal), returns.Count, returns.Sum(s => s.Total),
            voided.Count, voided.Sum(s => s.Total), lineDiscounts + done.Where(s => s.DocumentType != PosDocumentType.Return).Sum(s => s.CartDiscount),
            done.Sum(s => s.Tip), byMethod, cash);
    }

    public async Task<IReadOnlyList<ShiftReportDto>> ShiftsAsync(Guid? branchId, DateOnly? businessDate, UserNames names, CancellationToken ct = default)
    {
        var list = new List<ShiftReportDto>();
        foreach (var s in await treasury.SessionsAsync(branchId, businessDate, ct).ConfigureAwait(false))
        {
            if (await ReportAsync(s.Id, names, ct).ConfigureAwait(false) is { } r)
            {
                list.Add(r);
            }
        }

        return list;
    }

    /// <summary>End-of-day summary of a branch (all its shifts of that day).</summary>
    public async Task<DaySummaryDto?> DayAsync(Guid? branchId, DateOnly? businessDate, UserNames names, CancellationToken ct = default)
    {
        var branch = branchId ?? (await setup.CurrentTillAsync(ct).ConfigureAwait(false))?.BranchId;
        if (branch is not { } b)
        {
            return null;
        }

        var date = businessDate ?? Today;
        var name = (await branches.ListActiveAsync(ct).ConfigureAwait(false)).FirstOrDefault(x => x.Id == b)?.Name ?? "—";
        var shifts = (await ShiftsAsync(b, date, names, ct).ConfigureAwait(false)).OrderBy(s => s.Shift.OpenedAtUtc).ToList();
        var byMethod = shifts.SelectMany(s => s.ByMethod).GroupBy(m => m.MethodId)
            .Select(g => new MethodTotal(g.Key, g.First().Method, g.First().Kind, g.Sum(x => x.Amount), g.Sum(x => x.Count))).ToList();
        return new DaySummaryDto(b, name, date, await treasury.IsDayClosedAsync(b, date, ct).ConfigureAwait(false), shifts.Sum(s => s.SalesCount),
            shifts.Sum(s => s.SalesTotal), shifts.Sum(s => s.CreditSales), shifts.Sum(s => s.Returns),
            shifts.Sum(s => s.Shift.Status == 1 ? s.Shift.ExpectedCash : s.Cash.Expected), shifts.Sum(s => s.Shift.CountedCash),
            shifts.Sum(s => s.Shift.Difference), byMethod, shifts);
    }

    public async Task<TreasuryResult> CloseDayAsync(DayCloseRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var branch = r.BranchId ?? (await setup.CurrentTillAsync(ct).ConfigureAwait(false))?.BranchId;
        return branch is { } b
            ? await treasury.CloseDayAsync(b, r.BusinessDate ?? Today, r.Note, ct).ConfigureAwait(false)
            : TreasuryResult.Fail("day.branch", "Choose the branch.");
    }

    public async Task<TreasuryResult> ReopenDayAsync(DayCloseRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var branch = r.BranchId ?? (await setup.CurrentTillAsync(ct).ConfigureAwait(false))?.BranchId;
        return branch is { } b
            ? await treasury.ReopenDayAsync(b, r.BusinessDate ?? Today, ct).ConfigureAwait(false)
            : TreasuryResult.Fail("day.branch", "Choose the branch.");
    }
}
