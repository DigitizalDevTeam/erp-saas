using System.Globalization;
using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using ErpPos.Sales.Domain;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;

namespace ErpPos.Sales.Infrastructure;

/// <summary>
/// A4 sales documents (PRINT-DOCUMENTS #1, #3–#7) in one layout, and the customer statement (#10).
/// Delivery notes print quantities without prices; drafts and voided documents are marked.
/// </summary>
public sealed class SalesDocPrints(ErpPosDbContext db, IDocumentBrandingSource branding, SalesDocService docs)
{
    private static readonly Dictionary<SalesDocType, (string En, string Pt)> Titles = new()
    {
        [SalesDocType.Quotation] = ("Quotation", "Orçamento"),
        [SalesDocType.Proforma] = ("Proforma invoice", "Fatura proforma"),
        [SalesDocType.Proposal] = ("Proposal", "Proposta"),
        [SalesDocType.Invoice] = ("Invoice", "Fatura"),
        [SalesDocType.DeliveryNote] = ("Delivery note", "Guia de remessa"),
        [SalesDocType.CreditNote] = ("Credit note", "Nota de crédito"),
    };

    public async Task<RenderedDocument?> PrintAsync(Guid id, CancellationToken ct = default)
    {
        var doc = await db.Set<SalesDocument>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null)
        {
            return null;
        }

        var customer = await db.Set<Customer>().AsNoTracking().FirstAsync(c => c.Id == doc.CustomerId, ct).ConfigureAwait(false);
        var lines = await db.Set<SalesDocLine>().AsNoTracking().Where(l => l.DocumentId == id).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);
        var taxes = await db.Set<SalesDocTax>().AsNoTracking().Where(t => t.DocumentId == id).ToListAsync(ct).ConfigureAwait(false);
        var source = doc.SourceDocumentId is { } sid
            ? await db.Set<SalesDocument>().AsNoTracking().Where(d => d.Id == sid).Select(d => d.Number).FirstOrDefaultAsync(ct).ConfigureAwait(false)
            : null;
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var pt = b.Language.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        string W(string en, string p) => pt ? p : en;
        string M(decimal v) => Layouts.Money(v, b.Language);
        string Q(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        var priced = doc.Type != SalesDocType.DeliveryNote;
        var rates = taxes.GroupBy(t => t.LineId).ToDictionary(g => g.Key, g => g.Sum(t => t.RatePercent));
        var offer = doc.Type is SalesDocType.Quotation or SalesDocType.Proforma or SalesDocType.Proposal;

        return Layouts.A4(b, pt ? Titles[doc.Type].Pt : Titles[doc.Type].En, doc.Number.Length == 0 ? W("DRAFT", "RASCUNHO") : doc.Number, doc.Date, c => c.Column(col =>
        {
            col.Spacing(3);
            if (doc.Status == SalesDocStatus.Voided)
            {
                col.Item().AlignRight().Text(W("VOIDED", "ANULADO")).FontColor(Colors.Red.Medium).Bold();
            }

            col.Item().Row(row =>
            {
                row.RelativeItem().Column(cc =>
                {
                    cc.Item().Text(W("Customer", "Cliente")).FontSize(8).FontColor(Colors.Grey.Darken1);
                    cc.Item().Text(customer.Name).Bold();
                    if (!string.IsNullOrWhiteSpace(customer.TaxNumber))
                    {
                        cc.Item().Text($"NUIT: {customer.TaxNumber}");
                    }

                    if (!string.IsNullOrWhiteSpace(customer.Address))
                    {
                        cc.Item().Text(customer.Address);
                    }
                });
                row.ConstantItem(210).Column(cc =>
                {
                    if (!string.IsNullOrWhiteSpace(doc.CustomerReference))
                    {
                        cc.Item().Text($"{W("Your ref.", "V/ referência")}: {doc.CustomerReference}");
                    }

                    if (source is not null)
                    {
                        cc.Item().Text($"{W("From", "Origem")}: {source}");
                    }

                    if (doc.DueDate is { } due)
                    {
                        cc.Item().Text($"{(offer ? W("Valid until", "Válido até") : W("Due date", "Vencimento"))}: {due:dd/MM/yyyy}").Bold();
                    }
                });
            });

            col.Item().PaddingTop(8).Table(t =>
            {
                t.ColumnsDefinition(cd =>
                {
                    cd.RelativeColumn(4);
                    cd.ConstantColumn(50);
                    if (priced)
                    {
                        cd.ConstantColumn(70);
                        cd.ConstantColumn(55);
                        cd.ConstantColumn(40);
                        cd.ConstantColumn(80);
                    }
                });
                var heads = new List<(string, bool)> { (W("Description", "Descrição"), false), (W("Qty", "Qtd"), true) };
                if (priced)
                {
                    heads.AddRange([(W("Unit price", "Preço unit."), true), (W("Discount", "Desconto"), true), (W("VAT", "IVA"), true), (W("Total", "Total"), true)]);
                }

                foreach (var (h, right) in heads)
                {
                    var cell = t.Cell().BorderBottom(0.8f).PaddingBottom(2);
                    (right ? cell.AlignRight() : cell).Text(h).Bold();
                }

                foreach (var l in lines)
                {
                    t.Cell().PaddingVertical(2).Text(l.Description);
                    t.Cell().PaddingVertical(2).AlignRight().Text(Q(l.Qty));
                    if (priced)
                    {
                        t.Cell().PaddingVertical(2).AlignRight().Text(M(l.UnitPrice));
                        t.Cell().PaddingVertical(2).AlignRight().Text(l.Discount == 0 ? string.Empty : M(l.Discount));
                        t.Cell().PaddingVertical(2).AlignRight().Text($"{rates.GetValueOrDefault(l.Id):0.##}%");
                        t.Cell().PaddingVertical(2).AlignRight().Text(M(l.Total));
                    }
                }
            });

            if (priced)
            {
                col.Item().PaddingTop(8).AlignRight().Width(260).Column(tc =>
                {
                    void Row(string label, string value, bool bold = false) => tc.Item().Row(r =>
                    {
                        var a = r.RelativeItem().Text(label);
                        var v = r.AutoItem().Text(value);
                        if (bold)
                        {
                            a.Bold();
                            v.Bold();
                        }
                    });

                    Row(W("Net", "Valor líquido"), M(doc.NetTotal));
                    foreach (var g in taxes.GroupBy(x => x.RatePercent).OrderBy(g => g.Key))
                    {
                        Row($"{W("VAT", "IVA")} {g.Key:0.##}% ({W("base", "base")} {M(g.Sum(x => x.BaseAmount))})", M(g.Sum(x => x.TaxAmount)));
                    }

                    Row(W("Total", "Total"), $"{M(doc.Total)} {b.Currency}", bold: true);
                });
            }

            if (!string.IsNullOrWhiteSpace(doc.Note))
            {
                col.Item().PaddingTop(10).Text(doc.Note).FontSize(9).Italic();
            }

            if (doc.Type == SalesDocType.DeliveryNote)
            {
                col.Item().PaddingTop(30).Row(r =>
                {
                    r.RelativeItem().Column(s => { s.Item().LineHorizontal(0.5f); s.Item().Text(W("Delivered by", "Entregue por")).FontSize(8); });
                    r.ConstantItem(40);
                    r.RelativeItem().Column(s => { s.Item().LineHorizontal(0.5f); s.Item().Text(W("Received by (customer)", "Recebido por (cliente)")).FontSize(8); });
                });
            }
        }));
    }

    /// <summary>Customer statement (#10): every invoice, credit note, POS credit sale and receipt with the running balance.</summary>
    public async Task<RenderedDocument?> StatementAsync(Guid customerId, CancellationToken ct = default)
    {
        var st = await docs.StatementAsync(customerId, ct).ConfigureAwait(false);
        if (st is null)
        {
            return null;
        }

        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var pt = b.Language.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        string W(string en, string p) => pt ? p : en;
        string M(decimal v) => Layouts.Money(v, b.Language);
        var today = DateOnly.FromDateTime(DateTime.Now);
        return Layouts.A4(b, W("Customer statement", "Extrato de cliente"), string.Empty, today, c => c.Column(col =>
        {
            col.Spacing(3);
            col.Item().Text(st.Customer).Bold().FontSize(11);
            if (!string.IsNullOrWhiteSpace(st.TaxNumber))
            {
                col.Item().Text($"NUIT: {st.TaxNumber}");
            }

            col.Item().PaddingTop(6).Table(t =>
            {
                t.ColumnsDefinition(cd =>
                {
                    cd.ConstantColumn(70);
                    cd.RelativeColumn();
                    cd.ConstantColumn(70);
                    cd.ConstantColumn(80);
                    cd.ConstantColumn(80);
                    cd.ConstantColumn(85);
                });
                foreach (var (h, right) in new[] { (W("Date", "Data"), false), (W("Document", "Documento"), false), (W("Due", "Venc."), false), (W("Debit", "Débito"), true),
                             (W("Credit", "Crédito"), true), (W("Balance", "Saldo"), true) })
                {
                    var cell = t.Cell().BorderBottom(0.8f).PaddingBottom(2);
                    (right ? cell.AlignRight() : cell).Text(h).Bold();
                }

                foreach (var r in st.Rows)
                {
                    t.Cell().PaddingVertical(2).Text($"{r.Date:dd/MM/yyyy}");
                    t.Cell().PaddingVertical(2).Text(r.Number);
                    t.Cell().PaddingVertical(2).Text(r.DueDate is { } d ? $"{d:dd/MM/yyyy}" : string.Empty);
                    t.Cell().PaddingVertical(2).AlignRight().Text(r.Debit == 0 ? string.Empty : M(r.Debit));
                    t.Cell().PaddingVertical(2).AlignRight().Text(r.Credit == 0 ? string.Empty : M(r.Credit));
                    t.Cell().PaddingVertical(2).AlignRight().Text(M(r.Balance));
                }
            });
            col.Item().PaddingTop(8).AlignRight().Text($"{W("Balance due", "Saldo em dívida")}: {M(st.Balance)} {b.Currency}").Bold().FontSize(11);
            if (st.Overdue > 0)
            {
                col.Item().AlignRight().Text($"{W("Overdue", "Vencido")}: {M(st.Overdue)}").FontColor(Colors.Red.Medium);
            }
        }));
    }
}
