using System.Globalization;
using ErpPos.Inventory.Contracts;
using ErpPos.Platform.Data;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Domain;
using ErpPos.Treasury.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Infrastructure;

/// <summary>
/// Restaurant reports (erp-saas "Restaurant Reports"): sales by category / product / waiter, cancellations,
/// discounts, best sellers, gross profit and cash discrepancies. Sales are the paid restaurant orders
/// (not voided), net of returned quantities.
/// </summary>
public sealed class RestaurantReportService(ErpPosDbContext db, IProductDirectory products, ITreasuryGateway treasury)
{
    private sealed record SoldLine(Guid SaleId, Guid ProductId, string Description, decimal Qty, decimal Net, decimal Cost);

    public async Task<IReadOnlyList<RestaurantReportRowDto>> ReportAsync(string kind, DateOnly from, DateOnly to, Guid? branchId, UserNames names,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (to < from)
        {
            (from, to) = (to, from);
        }

        return kind switch
        {
            RestaurantReports.ByCategory => await ByCategoryAsync(from, to, branchId, ct).ConfigureAwait(false),
            RestaurantReports.ByProduct => await ByProductAsync(from, to, branchId, ct).ConfigureAwait(false),
            RestaurantReports.BestSelling => (await ByProductAsync(from, to, branchId, ct).ConfigureAwait(false)).OrderByDescending(r => r.Qty).Take(20).ToList(),
            RestaurantReports.GrossProfit => (await ByProductAsync(from, to, branchId, ct).ConfigureAwait(false)).OrderByDescending(r => r.Profit).ToList(),
            RestaurantReports.ByWaiter => await ByWaiterAsync(from, to, branchId, names, ct).ConfigureAwait(false),
            RestaurantReports.Cancellations => await CancellationsAsync(from, to, branchId, names, ct).ConfigureAwait(false),
            RestaurantReports.Discounts => await DiscountsAsync(from, to, branchId, names, ct).ConfigureAwait(false),
            RestaurantReports.CashDiscrepancies => await CashAsync(from, to, branchId, ct).ConfigureAwait(false),
            _ => [],
        };
    }

    /// <summary>Sales that paid a restaurant order in the period.</summary>
    private IQueryable<PosSale> RestaurantSales(DateOnly from, DateOnly to, Guid? branchId)
    {
        var saleIds = db.Set<TableOrder>().AsNoTracking().Where(o => o.SaleId != null).Select(o => o.SaleId!.Value);
        return db.Set<PosSale>().AsNoTracking()
            .Where(s => saleIds.Contains(s.Id) && s.Status == PosSaleStatus.Completed && s.BusinessDate >= from && s.BusinessDate <= to
                        && (branchId == null || s.BranchId == branchId));
    }

    private async Task<List<SoldLine>> SoldLinesAsync(DateOnly from, DateOnly to, Guid? branchId, CancellationToken ct)
    {
        var sales = RestaurantSales(from, to, branchId).Select(s => s.Id);
        var rows = await db.Set<PosSaleLine>().AsNoTracking().Where(l => sales.Contains(l.SaleId))
            .Select(l => new { l.SaleId, l.ProductId, l.Description, l.Qty, l.ReturnedQty, l.NetAmount, l.CostAmount })
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.Where(l => l.Qty > 0).Select(l =>
        {
            var share = Math.Clamp((l.Qty - l.ReturnedQty) / l.Qty, 0, 1);
            return new SoldLine(l.SaleId, l.ProductId, l.Description, l.Qty - l.ReturnedQty, Math.Round(l.NetAmount * share, 2), Math.Round(l.CostAmount * share, 2));
        }).Where(l => l.Qty > 0).ToList();
    }

    private static RestaurantReportRowDto Row(string label, string? detail, int count, IReadOnlyCollection<SoldLine> lines)
    {
        var net = lines.Sum(l => l.Net);
        var cost = lines.Sum(l => l.Cost);
        return new RestaurantReportRowDto(label, detail, count, lines.Sum(l => l.Qty), net, cost, net - cost, net == 0 ? 0 : Math.Round((net - cost) / net * 100, 1));
    }

    private async Task<List<RestaurantReportRowDto>> ByProductAsync(DateOnly from, DateOnly to, Guid? branchId, CancellationToken ct) =>
        (await SoldLinesAsync(from, to, branchId, ct).ConfigureAwait(false))
            .GroupBy(l => l.ProductId)
            .Select(g => Row(g.First().Description, null, g.Select(l => l.SaleId).Distinct().Count(), g.ToList()))
            .OrderByDescending(r => r.Amount).ToList();

    private async Task<List<RestaurantReportRowDto>> ByCategoryAsync(DateOnly from, DateOnly to, Guid? branchId, CancellationToken ct)
    {
        var lines = await SoldLinesAsync(from, to, branchId, ct).ConfigureAwait(false);
        var categories = await products.CategoryNamesAsync(lines.Select(l => l.ProductId).Distinct().ToList(), ct).ConfigureAwait(false);
        return lines.GroupBy(l => categories.GetValueOrDefault(l.ProductId) ?? "—")
            .Select(g => Row(g.Key, null, g.Select(l => l.SaleId).Distinct().Count(), g.ToList()))
            .OrderByDescending(r => r.Amount).ToList();
    }

    private async Task<List<RestaurantReportRowDto>> ByWaiterAsync(DateOnly from, DateOnly to, Guid? branchId, UserNames names, CancellationToken ct)
    {
        var lines = await SoldLinesAsync(from, to, branchId, ct).ConfigureAwait(false);
        var saleIds = lines.Select(l => l.SaleId).Distinct().ToList();
        var orders = await db.Set<TableOrder>().AsNoTracking().Where(o => o.SaleId != null && saleIds.Contains(o.SaleId.Value))
            .Select(o => new { SaleId = o.SaleId!.Value, o.WaiterId, o.Guests }).ToListAsync(ct).ConfigureAwait(false);
        var waiterOf = orders.ToDictionary(o => o.SaleId, o => o.WaiterId);
        var who = await names(orders.Where(o => o.WaiterId != null).Select(o => o.WaiterId!.Value).Distinct().ToList(), ct).ConfigureAwait(false);
        return lines.GroupBy(l => waiterOf.GetValueOrDefault(l.SaleId))
            .Select(g =>
            {
                var sales = g.Select(l => l.SaleId).Distinct().ToList();
                var guests = orders.Where(o => sales.Contains(o.SaleId)).Sum(o => o.Guests);
                return Row(g.Key is { } w ? who.GetValueOrDefault(w) ?? "?" : "—", guests > 0 ? guests.ToString(CultureInfo.InvariantCulture) : null, sales.Count, g.ToList());
            })
            .OrderByDescending(r => r.Amount).ToList();
    }

    /// <summary>Lines voided on restaurant orders (after they were sent), with the reason and who voided them.</summary>
    private async Task<List<RestaurantReportRowDto>> CancellationsAsync(DateOnly from, DateOnly to, Guid? branchId, UserNames names, CancellationToken ct)
    {
        var start = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var rows = await db.Set<TableOrderLine>().AsNoTracking()
            .Where(l => l.Status == OrderLineStatus.Cancelled && l.VoidedAtUtc >= start && l.VoidedAtUtc < end)
            .Join(db.Set<TableOrder>().AsNoTracking().Where(o => branchId == null || o.BranchId == branchId), l => l.OrderId, o => o.Id,
                (l, o) => new { o.Number, l.Description, l.Qty, l.UnitPrice, l.VoidReason, l.VoidedBy, l.VoidedAtUtc, l.CostAmount })
            .ToListAsync(ct).ConfigureAwait(false);
        var who = await names(rows.Where(r => r.VoidedBy != null).Select(r => r.VoidedBy!.Value).Distinct().ToList(), ct).ConfigureAwait(false);
        return rows.OrderByDescending(r => r.VoidedAtUtc).Select(r => new RestaurantReportRowDto(
            $"{r.Number} · {r.Description}",
            string.Join(" — ", new[] { r.VoidReason, r.VoidedBy is { } u ? who.GetValueOrDefault(u) : null }.Where(x => !string.IsNullOrWhiteSpace(x))),
            1, r.Qty, Math.Round(r.Qty * r.UnitPrice, 2), r.CostAmount, 0, 0)).ToList();
    }

    /// <summary>Restaurant sales with a discount (bill or line), one row per sale.</summary>
    private async Task<List<RestaurantReportRowDto>> DiscountsAsync(DateOnly from, DateOnly to, Guid? branchId, UserNames names, CancellationToken ct)
    {
        var sales = await RestaurantSales(from, to, branchId)
            .Select(s => new { s.Id, s.Number, s.BusinessDate, s.UserId, s.CartDiscount, s.Total }).ToListAsync(ct).ConfigureAwait(false);
        var ids = sales.Select(s => s.Id).ToList();
        var lineDiscounts = (await db.Set<PosSaleLine>().AsNoTracking().Where(l => ids.Contains(l.SaleId) && l.Discount > 0)
                .Select(l => new { l.SaleId, l.Discount }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(l => l.SaleId).ToDictionary(g => g.Key, g => g.Sum(l => l.Discount));
        var who = await names(sales.Where(s => s.UserId != null).Select(s => s.UserId!.Value).Distinct().ToList(), ct).ConfigureAwait(false);
        // The bill discount is spread over the lines, so the line discounts already hold it.
        return sales.Select(s => new { s, Discount = lineDiscounts.TryGetValue(s.Id, out var d) ? d : s.CartDiscount })
            .Where(x => x.Discount > 0)
            .OrderByDescending(x => x.s.BusinessDate)
            .Select(x => new RestaurantReportRowDto(x.s.Number,
                x.s.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + (x.s.UserId is { } u ? " · " + who.GetValueOrDefault(u) : string.Empty),
                1, 0, x.s.Total, x.Discount, 0, x.s.Total + x.Discount == 0 ? 0 : Math.Round(x.Discount / (x.s.Total + x.Discount) * 100, 1)))
            .ToList();
    }

    /// <summary>Closed shifts whose counted cash differs from the expected cash (the last 93 days at most).</summary>
    private async Task<List<RestaurantReportRowDto>> CashAsync(DateOnly from, DateOnly to, Guid? branchId, CancellationToken ct)
    {
        if (to.DayNumber - from.DayNumber > 92)
        {
            from = to.AddDays(-92);
        }

        var rows = new List<RestaurantReportRowDto>();
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            foreach (var s in await treasury.SessionsAsync(branchId, day, ct).ConfigureAwait(false))
            {
                if (s.Status != 0 && s.Difference != 0)
                {
                    rows.Add(new RestaurantReportRowDto(s.Number, s.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), 1, 0, s.CountedCash, s.ExpectedCash,
                        s.Difference, 0));
                }
            }
        }

        return rows;
    }
}
