using System.Globalization;
using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using ErpPos.Sales.Domain;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;

namespace ErpPos.Sales.Infrastructure;

/// <summary>
/// The 80 mm POS receipt (#21) and its re-print (#23, marked "2ª VIA"), rendered on the Hub with
/// the shared roll layout in the language of the PC asking.
/// </summary>
public sealed class PosPrints(ErpPosDbContext db, IDocumentBrandingSource branding)
{
    /// <param name="cashier">Name of the user who sold (resolved by the caller).</param>
    public async Task<RenderedDocument?> ReceiptAsync(Guid saleId, bool copy, string? cashier, CancellationToken ct = default)
    {
        var sale = await db.Set<PosSale>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == saleId, ct).ConfigureAwait(false);
        if (sale is null)
        {
            return null;
        }

        var lines = await db.Set<PosSaleLine>().AsNoTracking().Where(l => l.SaleId == saleId).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);
        var taxes = (await db.Set<PosSaleTax>().AsNoTracking().Where(t => t.SaleId == saleId).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(t => t.RatePercent).OrderBy(g => g.Key).Select(g => (Rate: g.Key, Base: g.Sum(x => x.BaseAmount), Tax: g.Sum(x => x.TaxAmount))).ToList();
        var methods = await db.Set<PaymentMethod>().AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name, ct).ConfigureAwait(false);
        var payments = await db.Set<PosPayment>().AsNoTracking().Where(p => p.SaleId == saleId).ToListAsync(ct).ConfigureAwait(false);
        var customer = sale.CustomerId is { } cid ? await db.Set<Customer>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct).ConfigureAwait(false) : null;
        var till = await db.Set<Till>().AsNoTracking().Where(t => t.Id == sale.TillId).Select(t => t.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var original = sale.OriginalSaleId is { } oid
            ? await db.Set<PosSale>().AsNoTracking().Where(s => s.Id == oid).Select(s => s.Number).FirstOrDefaultAsync(ct).ConfigureAwait(false)
            : null;
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        string T(string key) => DocText.Get(key, b.Language);
        string M(decimal v) => Layouts.Money(v, b.Language);
        string Q(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        return Layouts.Roll80(b, T("pos_" + (int)sale.DocumentType), sale.Number, sale.SoldAtUtc.ToLocalTime(), c => c.Column(col =>
        {
            if (copy)
            {
                col.Item().AlignCenter().Text(T("copy")).FontSize(10).Bold();
            }

            if (sale.Status == PosSaleStatus.Voided)
            {
                col.Item().AlignCenter().Text(T("voidedDoc")).FontSize(10).Bold();
            }

            // Who bought: a named customer prints with NUIT; otherwise "Consumidor final".
            col.Item().Text(customer is { IsWalkIn: false } ? customer.Name : T("walkIn")).SemiBold();
            if (customer is { IsWalkIn: false, TaxNumber: { } nuit })
            {
                col.Item().Text($"{T("taxNumber")}: {nuit}").FontSize(7.5f);
            }

            if (original is not null)
            {
                col.Item().Text($"{T("originalDoc")}: {original}").FontSize(7.5f);
            }

            col.Item().PaddingVertical(3).LineHorizontal(0.5f);
            foreach (var l in lines)
            {
                col.Item().PaddingTop(2).Text(l.Description);
                col.Item().Row(r =>
                {
                    r.RelativeItem().Text($"  {Q(l.Qty)} x {M(l.UnitPrice)}").FontSize(8);
                    r.AutoItem().Text(M(l.Total)).FontSize(8.5f);
                });
                if (l.Discount > 0)
                {
                    col.Item().Text($"  {T("discount")} -{M(l.Discount)}").FontSize(7.5f);
                }
            }

            col.Item().PaddingVertical(4).LineHorizontal(0.5f);
            if (sale.CartDiscount > 0)
            {
                col.Item().Row(r => { r.RelativeItem().Text(T("discount")); r.AutoItem().Text($"-{M(sale.CartDiscount)}"); });
            }

            foreach (var (rate, baseAmount, tax) in taxes)
            {
                col.Item().Row(r =>
                {
                    r.RelativeItem().Text($"{T("vatAt")} {rate:0.##}%  ({T("base")} {M(baseAmount)})").FontSize(7.5f);
                    r.AutoItem().Text(M(tax)).FontSize(7.5f);
                });
            }

            col.Item().PaddingTop(2).Row(r =>
            {
                r.RelativeItem().Text(T("total")).FontSize(12).Bold();
                r.AutoItem().Text($"{M(sale.Total)} {b.Currency}").FontSize(12).Bold();
            });
            if (sale.Tip > 0)
            {
                col.Item().Row(r => { r.RelativeItem().Text(T("tip")); r.AutoItem().Text(M(sale.Tip)); });
            }

            foreach (var p in payments)
            {
                col.Item().Row(r =>
                {
                    var label = sale.DocumentType == PosDocumentType.Return ? $"{T("refund")} · {methods.GetValueOrDefault(p.PaymentMethodId)}" : methods.GetValueOrDefault(p.PaymentMethodId) ?? "?";
                    r.RelativeItem().Text(p.Reference is null ? label : $"{label} ({p.Reference})").FontSize(8);
                    r.AutoItem().Text(M(p.Amount + (p.Kind == PaymentKind.Cash ? CashShare(sale, payments, p) : 0))).FontSize(8);
                });
            }

            if (sale.Change > 0)
            {
                col.Item().Row(r => { r.RelativeItem().Text(T("change")).SemiBold(); r.AutoItem().Text(M(sale.Change)).SemiBold(); });
            }

            if (sale.CreditDueDate is { } due)
            {
                col.Item().PaddingTop(2).Text($"{T("dueDate")}: {due:dd/MM/yyyy}").FontSize(8);
            }

            col.Item().PaddingTop(4).Text($"{T("till")}: {till}   {T("cashier")}: {cashier ?? "—"}").FontSize(7.5f);
            col.Item().AlignCenter().Text(T("computerProcessed")).FontSize(7).FontColor(Colors.Grey.Darken1);
        }));
    }

    /// <summary>The change handed back on a cash payment, so the receipt shows what the customer gave.</summary>
    private static decimal CashShare(PosSale sale, List<PosPayment> payments, PosPayment payment) =>
        sale.Change > 0 && payments.FindLastIndex(x => x.Kind == PaymentKind.Cash) == payments.IndexOf(payment) ? sale.Change : 0;
}
