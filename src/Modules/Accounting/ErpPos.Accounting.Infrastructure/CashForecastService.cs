using ErpPos.Accounting.Contracts;
using ErpPos.Platform.Data;
using ErpPos.Purchases.Domain;
using ErpPos.Sales.Domain;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Accounting.Infrastructure;

/// <summary>
/// Cash-flow forecast (erp-saas Treasury → Cash Flow, alerts): the money in all treasury accounts now, then week by
/// week what is expected in (open customer invoices by due date, billing contracts by their next dates) and out (open
/// supplier bills by due date, payment requests waiting to be paid). Overdue amounts fall in the first week; a week
/// ending below zero is an alert.
/// </summary>
public sealed class CashForecastService(ErpPosDbContext db, IClock clock)
{
    public async Task<CashForecastDto> ForecastAsync(int weeks, CancellationToken ct = default)
    {
        weeks = Math.Clamp(weeks, 1, 26);
        var today = DateOnly.FromDateTime(clock.UtcNow.LocalDateTime);
        var start = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)); // Monday of this week
        var end = start.AddDays(7 * weeks);

        var money = (await db.Set<MoneyMovement>().AsNoTracking().Select(m => new { m.Direction, m.Amount }).ToListAsync(ct).ConfigureAwait(false))
            .Sum(m => m.Direction == MoneyDirection.In ? m.Amount : -m.Amount);

        var items = new List<CashForecastItemDto>();
        items.AddRange(await CustomerInvoicesAsync(ct).ConfigureAwait(false));
        items.AddRange(await ContractsAsync(end, ct).ConfigureAwait(false));
        items.AddRange(await SupplierBillsAsync(ct).ConfigureAwait(false));
        items.AddRange(await RequestsAsync(ct).ConfigureAwait(false));

        var list = new List<CashForecastWeekDto>();
        var balance = money;
        for (var w = 0; w < weeks; w++)
        {
            var from = start.AddDays(7 * w);
            var to = from.AddDays(7);
            var inWeek = items.Where(i => (w == 0 ? i.Date < to : i.Date >= from && i.Date < to)).OrderBy(i => i.Date).ToList();
            var cashIn = inWeek.Where(i => i.Amount > 0).Sum(i => i.Amount);
            var cashOut = -inWeek.Where(i => i.Amount < 0).Sum(i => i.Amount);
            var closing = balance + cashIn - cashOut;
            list.Add(new CashForecastWeekDto(from, balance, cashIn, cashOut, closing, closing < 0, inWeek));
            balance = closing;
        }

        return new CashForecastDto(money, list);
    }

    private async Task<List<CashForecastItemDto>> CustomerInvoicesAsync(CancellationToken ct)
    {
        var invoices = await db.Set<SalesDocument>().AsNoTracking().Where(d => d.Type == SalesDocType.Invoice && d.Status == SalesDocStatus.Open)
            .Select(d => new { d.Id, d.Number, d.CustomerId, d.Date, d.DueDate, d.Total }).ToListAsync(ct).ConfigureAwait(false);
        if (invoices.Count == 0)
        {
            return [];
        }

        var ids = invoices.Select(i => i.Id).ToList();
        var received = (await (from a in db.Set<ReceiptAllocation>().AsNoTracking()
                               join r in db.Set<CustomerReceipt>().AsNoTracking() on a.ReceiptId equals r.Id
                               where ids.Contains(a.DocumentId) && r.VoidedAtUtc == null
                               select new { a.DocumentId, a.Amount }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(a => a.DocumentId).ToDictionary(g => g.Key, g => g.Sum(a => a.Amount));
        var credited = (await db.Set<SalesDocument>().AsNoTracking()
                .Where(d => d.Type == SalesDocType.CreditNote && d.SourceDocumentId != null && ids.Contains(d.SourceDocumentId.Value)
                            && (d.Status == SalesDocStatus.Open || d.Status == SalesDocStatus.Closed))
                .Select(d => new { Id = d.SourceDocumentId!.Value, d.Total }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(d => d.Id).ToDictionary(g => g.Key, g => g.Sum(d => d.Total));
        var names = await CustomerNamesAsync(invoices.Select(i => i.CustomerId).Distinct().ToList(), ct).ConfigureAwait(false);
        return invoices.Select(i => new CashForecastItemDto(i.DueDate ?? i.Date, 0, i.Number, names.GetValueOrDefault(i.CustomerId) ?? "?",
                i.Total - received.GetValueOrDefault(i.Id) - credited.GetValueOrDefault(i.Id)))
            .Where(i => i.Amount > 0).ToList();
    }

    /// <summary>Each due date of each active contract up to the horizon, at the contract's period total.</summary>
    private async Task<List<CashForecastItemDto>> ContractsAsync(DateOnly until, CancellationToken ct)
    {
        var contracts = await db.Set<BillingContract>().AsNoTracking().Where(c => c.Status == BillingStatus.Active && c.NextDate < until).ToListAsync(ct).ConfigureAwait(false);
        if (contracts.Count == 0)
        {
            return [];
        }

        var ids = contracts.Select(c => c.Id).ToList();
        var totals = (await db.Set<BillingContractLine>().AsNoTracking().Where(l => ids.Contains(l.ContractId)).Select(l => new { l.ContractId, l.Qty, l.UnitPrice })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(l => l.ContractId).ToDictionary(g => g.Key, g => Math.Round(g.Sum(l => l.Qty * l.UnitPrice), 2));
        var names = await CustomerNamesAsync(contracts.Select(c => c.CustomerId).Distinct().ToList(), ct).ConfigureAwait(false);
        var items = new List<CashForecastItemDto>();
        foreach (var c in contracts)
        {
            for (var date = c.NextDate; date < until && (c.EndDate is null || date <= c.EndDate); date = date.AddMonths(c.IntervalMonths))
            {
                // Collected when due: the invoice date plus the contract's payment days.
                items.Add(new CashForecastItemDto(date.AddDays(c.DueDays), 1, c.Number, names.GetValueOrDefault(c.CustomerId) ?? "?", totals.GetValueOrDefault(c.Id)));
            }
        }

        return items;
    }

    private async Task<List<CashForecastItemDto>> SupplierBillsAsync(CancellationToken ct)
    {
        var bills = await db.Set<PurchaseDocument>().AsNoTracking().Where(d => d.Type == PurchaseDocType.Bill && d.Status == PurchaseDocStatus.Open)
            .Select(d => new { d.Id, d.Number, d.VendorId, d.Date, d.DueDate, d.Total }).ToListAsync(ct).ConfigureAwait(false);
        if (bills.Count == 0)
        {
            return [];
        }

        var ids = bills.Select(b => b.Id).ToList();
        var paid = (await (from a in db.Set<PaymentAllocation>().AsNoTracking()
                           join p in db.Set<SupplierPayment>().AsNoTracking() on a.PaymentId equals p.Id
                           where ids.Contains(a.DocumentId) && p.VoidedAtUtc == null
                           select new { a.DocumentId, a.Amount }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(a => a.DocumentId).ToDictionary(g => g.Key, g => g.Sum(a => a.Amount));
        var vendorIds = bills.Select(b => b.VendorId).Distinct().ToList();
        var vendors = await db.Set<Vendor>().AsNoTracking().Where(v => vendorIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Name, ct).ConfigureAwait(false);
        return bills.Select(b => new CashForecastItemDto(b.DueDate ?? b.Date, 2, b.Number, vendors.GetValueOrDefault(b.VendorId) ?? "?",
                -(b.Total - paid.GetValueOrDefault(b.Id))))
            .Where(i => i.Amount < 0).ToList();
    }

    private async Task<List<CashForecastItemDto>> RequestsAsync(CancellationToken ct) =>
        (await db.Set<PaymentRequest>().AsNoTracking()
            .Where(r => r.Status == PaymentRequestStatus.Submitted || r.Status == PaymentRequestStatus.Approved)
            .Select(r => new { r.Number, r.Payee, r.Date, r.DueDate, r.Amount }).ToListAsync(ct).ConfigureAwait(false))
        .Select(r => new CashForecastItemDto(r.DueDate ?? r.Date, 3, r.Number, r.Payee, -r.Amount)).ToList();

    private async Task<Dictionary<Guid, string>> CustomerNamesAsync(List<Guid> ids, CancellationToken ct) =>
        await db.Set<Customer>().AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct).ConfigureAwait(false);
}
