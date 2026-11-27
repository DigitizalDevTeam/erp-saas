using ErpPos.Platform.Data;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Domain;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Infrastructure;

/// <summary>Customers (go-live core) and their account balance.</summary>
public sealed class CustomerService(ErpPosDbContext db, IDocumentNumbering numbering, IClock clock)
{
    public async Task<IReadOnlyList<CustomerDto>> ListAsync(string? search, bool includeInactive, CancellationToken ct = default)
    {
        var q = db.Set<Customer>().AsNoTracking().Where(c => !c.IsDeleted && (includeInactive || c.IsActive));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(c => c.Name.Contains(s) || c.Code.Contains(s) || (c.TaxNumber != null && c.TaxNumber.Contains(s)) || (c.Phone != null && c.Phone.Contains(s)));
        }

        return await q.OrderByDescending(c => c.IsWalkIn).ThenBy(c => c.Name).Take(500).Select(c => Dto(c)).ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<CustomerDto?> GetAsync(Guid id, CancellationToken ct = default) =>
        await db.Set<Customer>().AsNoTracking().Where(c => c.Id == id).Select(c => Dto(c)).FirstOrDefaultAsync(ct).ConfigureAwait(false);

    public async Task<SalesResult> SaveAsync(Guid? id, SaveCustomerRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Name))
        {
            return SalesResult.Fail("customer.name", "Enter the customer's name.");
        }

        if (r.CreditLimit < 0 || r.CreditDays is < 0 or > 365)
        {
            return SalesResult.Fail("customer.credit", "The credit limit can't be negative and credit days are 0–365.");
        }

        var taxNumber = string.IsNullOrWhiteSpace(r.TaxNumber) ? null : r.TaxNumber.Trim();
        if (taxNumber is not null && await db.Set<Customer>().AnyAsync(c => c.TaxNumber == taxNumber && c.Id != id && !c.IsDeleted, ct).ConfigureAwait(false))
        {
            return SalesResult.Fail("customer.nuit_taken", "Another customer has this NUIT.");
        }

        var c = id is { } existing ? await db.Set<Customer>().FirstOrDefaultAsync(x => x.Id == existing, ct).ConfigureAwait(false) : null;
        if (id is not null && c is null)
        {
            return SalesResult.Fail("customer.not_found", "Customer not found.");
        }

        if (c is null)
        {
            var code = string.IsNullOrWhiteSpace(r.Code)
                ? await numbering.NextAsync("customer", DateOnly.FromDateTime(clock.UtcNow.UtcDateTime), null, ct).ConfigureAwait(false)
                : r.Code.Trim().ToUpperInvariant();
            if (await db.Set<Customer>().AnyAsync(x => x.Code == code, ct).ConfigureAwait(false))
            {
                return SalesResult.Fail("customer.code_taken", "Another customer has this code.");
            }

            c = new Customer(code, r.Name);
            db.Add(c);
        }

        c.Name = r.Name.Trim();
        (c.TaxNumber, c.Phone, c.Email, c.Address, c.Note) = (taxNumber, Clean(r.Phone), Clean(r.Email), Clean(r.Address), Clean(r.Note));
        (c.PriceLevelId, c.IsActive) = (r.PriceLevelId, r.IsActive || c.IsWalkIn);
        if (!c.IsWalkIn)
        {
            (c.CreditLimit, c.CreditDays) = (r.CreditLimit, r.CreditDays);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SalesResult.Ok(c.Id);
    }

    /// <summary>Outstanding and overdue (credits settle the oldest debits first).</summary>
    public async Task<CustomerBalanceDto?> BalanceAsync(Guid customerId, CancellationToken ct = default)
    {
        var c = await db.Set<Customer>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == customerId, ct).ConfigureAwait(false);
        if (c is null)
        {
            return null;
        }

        var entries = await db.Set<CustomerEntry>().AsNoTracking().Where(e => e.CustomerId == customerId)
            .Select(e => new { e.Date, e.DueDate, e.Debit, e.Credit }).ToListAsync(ct).ConfigureAwait(false);
        var outstanding = entries.Sum(e => e.Debit - e.Credit);
        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var credits = entries.Sum(e => e.Credit);
        var overdue = 0m;
        foreach (var d in entries.Where(e => e.Debit > 0).OrderBy(e => e.DueDate ?? e.Date))
        {
            var open = Math.Max(0, d.Debit - credits);
            credits = Math.Max(0, credits - d.Debit);
            if (open > 0 && (d.DueDate ?? d.Date) < today)
            {
                overdue += open;
            }
        }

        var available = c.CreditLimit > 0 ? Math.Max(0, c.CreditLimit - outstanding) : 0;
        return new CustomerBalanceDto(customerId, outstanding, overdue, c.CreditLimit, available);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static CustomerDto Dto(Customer c) =>
        new(c.Id, c.Code, c.Name, c.TaxNumber, c.Phone, c.Email, c.Address, c.CreditLimit, c.CreditDays, c.PriceLevelId, c.IsWalkIn, c.IsActive, c.Note);
}
