using ErpPos.Platform.Data.Platform;
using ErpPos.Sales.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Infrastructure;

/// <summary>
/// POS sales → ERP SaaS (P4, event sale.completed): what was sold, at which price, how it was paid, with ERP SaaS ids.
/// ERP SaaS applies it through its web POS code, so stock, invoice, accounts and reports update the same way.
/// <para>
/// Amounts are sent as the customer paid them: each line at its effective unit price (line and cart discounts are
/// already inside the line totals here), payments net of change, the tip apart. Voids and returns wait in the outbox
/// until ERP SaaS can apply them (not in <see cref="Types"/> yet).
/// </para>
/// </summary>
internal sealed class SalesCloudEvents : ICloudEventSource
{
    public IReadOnlyCollection<string> Types { get; } = ["sale.completed"];

    public async Task<object> BuildAsync(SyncOutboxEntry entry, CloudImportContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(context);
        var db = context.Db;
        var sale = await db.Set<PosSale>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == entry.AggregateId, ct).ConfigureAwait(false)
            ?? throw new CloudEventException("The sale is no longer here.");
        var lines = await db.Set<PosSaleLine>().AsNoTracking().Where(l => l.SaleId == sale.Id).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);
        var taxes = await db.Set<PosSaleTax>().AsNoTracking().Where(t => t.SaleId == sale.Id).ToListAsync(ct).ConfigureAwait(false);
        var payments = await db.Set<PosPayment>().AsNoTracking().Where(p => p.SaleId == sale.Id).ToListAsync(ct).ConfigureAwait(false);

        var branch = await context.CloudIdAsync("branches", sale.BranchId, ct).ConfigureAwait(false)
            ?? throw new CloudEventException("The sale's branch is not linked to ERP SaaS.");
        var warehouse = await context.CloudIdAsync("warehouses", sale.WarehouseId, ct).ConfigureAwait(false)
            ?? throw new CloudEventException("The sale's warehouse is not linked to ERP SaaS.");
        var customer = await context.CloudIdAsync("customers", sale.CustomerId, ct).ConfigureAwait(false);
        if (sale.DocumentType == PosDocumentType.CreditSale && customer is null)
        {
            throw new CloudEventException("The credit sale's customer is not in ERP SaaS yet (added at the till).");
        }

        var cloudLines = new List<object>();
        foreach (var l in lines)
        {
            var product = await context.CloudIdAsync("products", l.ProductId, ct).ConfigureAwait(false)
                ?? throw new CloudEventException($"The product \"{l.Description}\" is not in ERP SaaS.");
            var variant = await context.CloudIdAsync("product_variants", l.VariantId, ct).ConfigureAwait(false);
            var rate = taxes.Where(t => t.LineId == l.Id).Sum(t => t.RatePercent);
            var effective = l.Qty == 0 ? 0 : Math.Round((l.PriceIncludesTax ? l.Total : l.NetAmount) / l.Qty, 4);
            cloudLines.Add(new
            {
                product_id = product,
                variant_id = variant,
                description = l.Description,
                qty = l.Qty,
                unit_price = effective,
                price_includes_tax = l.PriceIncludesTax,
                tax_rate = rate,
                net = l.NetAmount,
                tax = l.TaxAmount,
                total = l.Total,
            });
        }

        // Payments net of change; the tip is sent apart (taken from the first payment that covers it).
        var tipLeft = sale.Tip;
        var cloudPayments = new List<object>();
        foreach (var p in payments)
        {
            var amount = p.Amount;
            if (tipLeft > 0)
            {
                var off = Math.Min(tipLeft, amount);
                amount -= off;
                tipLeft -= off;
            }

            if (amount > 0)
            {
                cloudPayments.Add(new { method = Method(p.Kind), amount, reference = p.Reference });
            }
        }

        if (sale.DocumentType != PosDocumentType.CashSale && cloudPayments.Count == 0)
        {
            // Credit sale / internal consumption: ERP SaaS books the whole amount on the account / at cost.
            cloudPayments.Add(new { method = sale.DocumentType == PosDocumentType.CreditSale ? "credit" : "cash", amount = sale.Total, reference = (string?)null });
        }

        var days = sale.CreditDueDate is { } due ? due.DayNumber - sale.BusinessDate.DayNumber : (int?)null;
        return new
        {
            client_order_id = sale.ClientOrderId == Guid.Empty ? sale.Id.ToString() : sale.ClientOrderId.ToString(),
            document_no = sale.Number,
            document_type = sale.DocumentType switch
            {
                PosDocumentType.CreditSale => "credit_sale",
                PosDocumentType.Internal => "internal_consumption",
                _ => "cash_sale",
            },
            business_date = sale.BusinessDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            sold_at = DateTime.SpecifyKind(sale.SoldAtUtc, DateTimeKind.Utc).ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            branch_id = branch,
            warehouse_id = warehouse,
            customer_id = customer,
            user_id = await context.CloudIdAsync("users", sale.UserId, ct).ConfigureAwait(false),
            credit_terms = days is > 0 ? $"{days} days" : null,
            discount = 0m,
            tip = sale.Tip,
            total = sale.Total,
            note = sale.Note,
            lines = cloudLines,
            payments = cloudPayments,
        };
    }

    private static string Method(PaymentKind kind) => kind switch
    {
        PaymentKind.Card => "card",
        PaymentKind.MobileMoney => "mpesa",
        PaymentKind.BankTransfer => "bank_transfer",
        PaymentKind.Credit => "credit",
        _ => "cash",
    };
}
