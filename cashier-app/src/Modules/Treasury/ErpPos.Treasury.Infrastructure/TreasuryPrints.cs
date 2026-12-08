using System.Globalization;
using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using ErpPos.Treasury.Domain;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;

namespace ErpPos.Treasury.Infrastructure;

/// <summary>Treasury vouchers (PHASE-06 #63–65): receipt, payment and transfer vouchers for one movement, with signatures.</summary>
public sealed class TreasuryPrints(ErpPosDbContext db, IDocumentBrandingSource branding)
{
    public async Task<RenderedDocument?> VoucherAsync(Guid movementId, CancellationToken ct = default)
    {
        var m = await db.Set<MoneyMovement>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == movementId, ct).ConfigureAwait(false);
        if (m is null)
        {
            return null;
        }

        var account = await db.Set<MoneyAccount>().AsNoTracking().Where(a => a.Id == m.AccountId).Select(a => a.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? "?";
        // A transfer: the other leg names the other account.
        var other = m.Kind == MoneyKind.Transfer
            ? await (from x in db.Set<MoneyMovement>().AsNoTracking()
                     join a in db.Set<MoneyAccount>().AsNoTracking() on x.AccountId equals a.Id
                     where x.SourceType == m.SourceType && x.SourceId == m.SourceId && x.Id != m.Id
                     select a.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false)
            : null;
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var pt = b.Language.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        string W(string en, string p) => pt ? p : en;
        var title = m.Kind == MoneyKind.Transfer ? W("Transfer voucher", "Talão de transferência")
            : m.Direction == MoneyDirection.In ? W("Receipt voucher", "Recibo de caixa")
            : W("Payment voucher", "Comprovativo de pagamento");
        return Layouts.A4(b, title, m.Number ?? m.Id.ToString("N")[..8], m.BusinessDate, c => c.Column(col =>
        {
            col.Spacing(6);
            col.Item().PaddingTop(10).Text(Layouts.Money(m.Amount, b.Language)).FontSize(22).Bold();
            if (m.Kind == MoneyKind.Transfer)
            {
                var (from, to) = m.Direction == MoneyDirection.Out ? (account, other) : (other, account);
                col.Item().Text($"{W("From", "De")}: {from ?? "?"}   →   {W("To", "Para")}: {to ?? "?"}").FontSize(12);
            }
            else
            {
                col.Item().Text($"{(m.Direction == MoneyDirection.In ? W("Received from", "Recebido de") : W("Paid to", "Pago a"))}: {m.Counterparty ?? "—"}").FontSize(12);
                col.Item().Text($"{(m.Direction == MoneyDirection.In ? W("Into", "Em") : W("From", "De"))}: {account}");
            }

            if (m.Category is { } category)
            {
                col.Item().Text($"{W("Category", "Categoria")}: {category}");
            }

            if (m.Reference is { } reference)
            {
                col.Item().Text($"{W("Reference", "Referência")}: {reference}");
            }

            if (m.Note is { } note)
            {
                col.Item().Text(note).Italic();
            }

            col.Item().Text($"{W("Posted", "Registado")}: {m.PostedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}").FontSize(8);
            col.Item().PaddingTop(50).Row(r =>
            {
                r.RelativeItem().Column(s => { s.Item().LineHorizontal(0.5f); s.Item().Text(W("Cashier", "Tesoureiro")).FontSize(8); });
                r.ConstantItem(40);
                r.RelativeItem().Column(s =>
                {
                    s.Item().LineHorizontal(0.5f);
                    s.Item().Text(m.Direction == MoneyDirection.In ? W("Paid by", "Entregue por") : W("Received by", "Recebido por")).FontSize(8);
                });
                r.ConstantItem(40);
                r.RelativeItem().Column(s => { s.Item().LineHorizontal(0.5f); s.Item().Text(W("Approved by", "Aprovado por")).FontSize(8); });
            });
        }));
    }
}
