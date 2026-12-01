using ErpPos.Platform.Data;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Domain;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Infrastructure;

/// <summary>
/// Recurring billing (erp-saas Billing Contracts). On each due date the contract's lines become an invoice through
/// the normal sales-document path (draft → issue), so numbering, VAT, the customer account and the books are the
/// same as for an invoice typed by hand. Missed dates are caught up one period at a time.
/// </summary>
public sealed class BillingService(ErpPosDbContext db, SalesDocService documents, IDocumentNumbering numbering, IClock clock)
{
    public const string Series = "billing_contract";

    private DateOnly Today => DateOnly.FromDateTime(clock.UtcNow.LocalDateTime);

    public async Task<IReadOnlyList<BillingContractDto>> ListAsync(int? status, CancellationToken ct = default)
    {
        var contracts = await db.Set<BillingContract>().AsNoTracking().Where(c => status == null || (int)c.Status == status)
            .OrderBy(c => c.NextDate).ToListAsync(ct).ConfigureAwait(false);
        var list = new List<BillingContractDto>();
        foreach (var c in contracts)
        {
            list.Add(await DtoAsync(c, withInvoices: false, ct).ConfigureAwait(false));
        }

        return list;
    }

    public async Task<BillingContractDto?> GetAsync(Guid id, CancellationToken ct = default) =>
        await db.Set<BillingContract>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct).ConfigureAwait(false) is { } c
            ? await DtoAsync(c, withInvoices: true, ct).ConfigureAwait(false)
            : null;

    public async Task<SalesDocResult> SaveAsync(Guid? id, SaveBillingContractRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.IntervalMonths is < 1 or > 24 || r.Lines.Count == 0 || r.Lines.Any(l => l.Qty <= 0 || l.UnitPrice < 0 || (l.ProductId is null && string.IsNullOrWhiteSpace(l.Description))))
        {
            return SalesDocResult.Fail("contract.values", "Enter the billing interval and lines with a description, a quantity and a price.");
        }

        if (r.EndDate is { } end && end < r.StartDate)
        {
            return SalesDocResult.Fail("contract.dates", "The end date is before the start.");
        }

        if (!await db.Set<Customer>().AnyAsync(c => c.Id == r.CustomerId && c.IsActive && !c.IsWalkIn, ct).ConfigureAwait(false))
        {
            return SalesDocResult.Fail("contract.customer", "Choose a named, active customer.");
        }

        BillingContract c;
        if (id is { } existing)
        {
            c = (await db.Set<BillingContract>().FirstOrDefaultAsync(x => x.Id == existing, ct).ConfigureAwait(false))!;
            if (c is null)
            {
                return SalesDocResult.Fail("contract.not_found", "Contract not found.");
            }

            var billed = await db.Set<BillingOccurrence>().AnyAsync(o => o.ContractId == c.Id, ct).ConfigureAwait(false);
            if (billed && (r.StartDate != c.StartDate || r.IntervalMonths != c.IntervalMonths))
            {
                return SalesDocResult.Fail("contract.billed", "The start and the interval can't change once invoices were made; end it and start a new contract.");
            }

            db.RemoveRange(await db.Set<BillingContractLine>().Where(l => l.ContractId == c.Id).ToListAsync(ct).ConfigureAwait(false));
            c.Revision++;
            if (!billed)
            {
                (c.StartDate, c.NextDate) = (r.StartDate, r.StartDate);
            }

            // Renewal: a later end date wakes up an ended contract.
            if (c.Status == BillingStatus.Ended && (r.EndDate is null || r.EndDate >= c.NextDate))
            {
                c.Status = BillingStatus.Active;
            }
        }
        else
        {
            c = new BillingContract(await numbering.NextAsync(Series, r.StartDate, null, ct).ConfigureAwait(false), r.CustomerId, r.StartDate, r.IntervalMonths);
            db.Add(c);
        }

        (c.CustomerId, c.Title, c.IntervalMonths, c.EndDate, c.DueDays, c.AutoIssue, c.Note) =
            (r.CustomerId, Clean(r.Title), r.IntervalMonths, r.EndDate, Math.Max(0, r.DueDays), r.AutoIssue, Clean(r.Note));
        var sort = 0;
        foreach (var l in r.Lines)
        {
            db.Add(new BillingContractLine(c.Id, l.Description.Trim(), l.Qty, l.UnitPrice) { ProductId = l.ProductId, TaxCodeId = l.TaxCodeId, Sort = sort++ });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SalesDocResult.Ok(c.Id, c.Number);
    }

    public async Task<SalesDocResult> SetStatusAsync(Guid id, BillingStatusRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var c = await db.Set<BillingContract>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (c is null || r.Status is < 0 or > 2)
        {
            return SalesDocResult.Fail("contract.not_found", "Contract not found.");
        }

        c.Status = (BillingStatus)r.Status;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SalesDocResult.Ok(c.Id, c.Number);
    }

    /// <summary>Makes every invoice due up to <paramref name="asOf"/> (today when null), one period at a time.</summary>
    public async Task<BillingRunResultDto> RunDueAsync(DateOnly? asOf = null, CancellationToken ct = default)
    {
        var day = asOf ?? Today;
        var created = 0;
        var errors = new List<string>();
        var due = await db.Set<BillingContract>().Where(c => c.Status == BillingStatus.Active && c.NextDate <= day).OrderBy(c => c.NextDate)
            .Select(c => c.Id).ToListAsync(ct).ConfigureAwait(false);
        foreach (var id in due)
        {
            for (var guard = 0; guard < 120; guard++)
            {
                var c = await db.Set<BillingContract>().FirstAsync(x => x.Id == id, ct).ConfigureAwait(false);
                if (c.Status != BillingStatus.Active || c.NextDate > day)
                {
                    break;
                }

                if (c.EndDate is { } end && c.NextDate > end)
                {
                    c.Status = BillingStatus.Ended;
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                    break;
                }

                var error = await InvoiceOnceAsync(c, ct).ConfigureAwait(false);
                if (error is not null)
                {
                    errors.Add($"{c.Number}: {error}");
                    break;
                }

                created++;
            }
        }

        return new BillingRunResultDto(created, errors);
    }

    /// <summary>One period: invoice (draft, then issued when the contract says so), occurrence, next date.</summary>
    private async Task<string?> InvoiceOnceAsync(BillingContract c, CancellationToken ct)
    {
        var periodStart = c.NextDate;
        var periodEnd = periodStart.AddMonths(c.IntervalMonths).AddDays(-1);
        var lines = await db.Set<BillingContractLine>().AsNoTracking().Where(l => l.ContractId == c.Id).OrderBy(l => l.Sort).ToListAsync(ct).ConfigureAwait(false);
        var request = new SaveSalesDocumentRequest(3, c.CustomerId, periodStart, periodStart.AddDays(c.DueDays), null, c.Number,
            $"{c.Title ?? c.Number} · {periodStart:dd/MM/yyyy} – {periodEnd:dd/MM/yyyy}", false,
            lines.Select(l => new SalesLineRequest(l.ProductId, null, l.Description, l.Qty, null, l.UnitPrice, true, 0, l.TaxCodeId is { } t ? [t] : null)).ToList());
        var draft = await documents.SaveDraftAsync(null, request, ct).ConfigureAwait(false);
        if (!draft.Success)
        {
            return draft.ErrorMessage;
        }

        var number = draft.Number ?? string.Empty;
        if (c.AutoIssue)
        {
            var issued = await documents.IssueAsync(draft.Id!.Value, ct).ConfigureAwait(false);
            if (!issued.Success)
            {
                return issued.ErrorMessage;
            }

            number = issued.Number ?? number;
        }

        var doc = await documents.GetAsync(draft.Id!.Value, ct).ConfigureAwait(false);
        db.Add(new BillingOccurrence(c.Id, periodStart, periodEnd, draft.Id!.Value, number, doc?.Summary.Total ?? 0));
        c.NextDate = periodStart.AddMonths(c.IntervalMonths);
        if (c.EndDate is { } end && c.NextDate > end)
        {
            c.Status = BillingStatus.Ended;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return null;
    }

    /// <summary>Reminders and renewals: invoices due within <paramref name="days"/> days, contracts ending within them.</summary>
    public async Task<IReadOnlyList<BillingContractDto>> UpcomingAsync(int days, CancellationToken ct = default)
    {
        var limit = Today.AddDays(Math.Clamp(days, 1, 365));
        var contracts = await db.Set<BillingContract>().AsNoTracking()
            .Where(c => c.Status == BillingStatus.Active && (c.NextDate <= limit || (c.EndDate != null && c.EndDate <= limit)))
            .OrderBy(c => c.NextDate).ToListAsync(ct).ConfigureAwait(false);
        var list = new List<BillingContractDto>();
        foreach (var c in contracts)
        {
            list.Add(await DtoAsync(c, withInvoices: false, ct).ConfigureAwait(false));
        }

        return list;
    }

    private async Task<BillingContractDto> DtoAsync(BillingContract c, bool withInvoices, CancellationToken ct)
    {
        var customer = await db.Set<Customer>().AsNoTracking().Where(x => x.Id == c.CustomerId).Select(x => x.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? "?";
        var lines = (await db.Set<BillingContractLine>().AsNoTracking().Where(l => l.ContractId == c.Id).OrderBy(l => l.Sort).ToListAsync(ct).ConfigureAwait(false))
            .Select(l => new BillingLineDto(l.Id, l.ProductId, l.Description, l.Qty, l.UnitPrice, l.TaxCodeId, Math.Round(l.Qty * l.UnitPrice, 2))).ToList();
        var invoices = withInvoices
            ? (await db.Set<BillingOccurrence>().AsNoTracking().Where(o => o.ContractId == c.Id).OrderByDescending(o => o.PeriodStart).ToListAsync(ct).ConfigureAwait(false))
                .Select(o => new BillingOccurrenceDto(o.PeriodStart, o.PeriodEnd, o.DocumentId, o.DocumentNumber, o.Total)).ToList()
            : [];
        return new BillingContractDto(c.Id, c.Number, c.CustomerId, customer, c.Title, c.StartDate, c.IntervalMonths, c.NextDate, c.EndDate, c.DueDays, c.AutoIssue,
            (int)c.Status, c.Revision, lines.Sum(l => l.Total), c.Note, lines, invoices);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
