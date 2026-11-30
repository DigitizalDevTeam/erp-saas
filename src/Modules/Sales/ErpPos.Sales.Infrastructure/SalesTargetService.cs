using ErpPos.Platform.Data;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Infrastructure;

/// <summary>Branch sales targets (PHASE-03 module 6) against actual net sales per month.</summary>
public sealed class SalesTargetService(ErpPosDbContext db)
{
    public async Task<IReadOnlyList<SalesTargetRowDto>> YearAsync(int year, CancellationToken ct = default)
    {
        var targets = await db.Set<SalesTarget>().AsNoTracking().Where(t => t.Year == year && !t.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
        var from = new DateOnly(year, 1, 1);
        var to = new DateOnly(year, 12, 31);

        // POS: sales and credit sales add, returns subtract; internal consumption and voided documents don't count.
        var pos = await db.Set<PosSale>().AsNoTracking()
            .Where(s => s.BusinessDate >= from && s.BusinessDate <= to && s.Status == PosSaleStatus.Completed && s.DocumentType != PosDocumentType.Internal)
            .Select(s => new { s.BranchId, s.BusinessDate.Month, Net = s.DocumentType == PosDocumentType.Return ? -s.NetTotal : s.NetTotal })
            .ToListAsync(ct).ConfigureAwait(false);

        // Sales documents: issued invoices add, credit notes subtract (they have no branch yet: company only).
        var docs = await db.Set<SalesDocument>().AsNoTracking()
            .Where(d => d.Date >= from && d.Date <= to && (d.Status == SalesDocStatus.Open || d.Status == SalesDocStatus.Closed)
                        && (d.Type == SalesDocType.Invoice || d.Type == SalesDocType.CreditNote))
            .Select(d => new { d.BranchId, d.Date.Month, Net = d.Type == SalesDocType.CreditNote ? -d.NetTotal : d.NetTotal })
            .ToListAsync(ct).ConfigureAwait(false);
        var all = pos.Select(p => (Branch: (Guid?)p.BranchId, p.Month, p.Net)).Concat(docs.Select(d => (Branch: d.BranchId, d.Month, d.Net))).ToList();

        var keys = targets.Select(t => (t.BranchId, t.Month)).Concat(all.Select(a => ((Guid?)null, a.Month)))
            .Concat(all.Where(a => a.Branch is not null).Select(a => (a.Branch, a.Month))).Distinct().ToList();
        return keys.Select(k =>
        {
            var target = targets.FirstOrDefault(t => t.BranchId == k.Item1 && t.Month == k.Month)?.Amount ?? 0;
            var actual = all.Where(a => a.Month == k.Month && (k.Item1 is null || a.Branch == k.Item1)).Sum(a => a.Net);
            return new SalesTargetRowDto(k.Item1, year, k.Month, target, actual, target == 0 ? 0 : Math.Round(actual / target * 100, 1));
        }).OrderBy(r => r.BranchId is null ? 0 : 1).ThenBy(r => r.BranchId).ThenBy(r => r.Month).ToList();
    }

    public async Task<SalesDocResult> SaveAsync(SaveSalesTargetRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Month is < 1 or > 12 || r.Year is < 2000 or > 2100 || r.Amount < 0)
        {
            return SalesDocResult.Fail("target.invalid", "Choose the year and month and an amount of zero or more.");
        }

        var row = await db.Set<SalesTarget>().FirstOrDefaultAsync(t => t.BranchId == r.BranchId && t.Year == r.Year && t.Month == r.Month && !t.IsDeleted, ct)
            .ConfigureAwait(false);
        if (row is null)
        {
            row = new SalesTarget(r.BranchId, r.Year, r.Month, r.Amount);
            db.Add(row);
        }
        else
        {
            row.Amount = r.Amount;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SalesDocResult.Ok(row.Id);
    }
}
