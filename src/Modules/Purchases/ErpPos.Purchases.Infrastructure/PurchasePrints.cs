using System.Globalization;
using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using ErpPos.Purchases.Domain;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;

namespace ErpPos.Purchases.Infrastructure;

/// <summary>
/// A4 purchase documents (PRINT-DOCUMENTS #12–#19): one layout for every type — supplier block,
/// lines (with lot on goods received), VAT per rate, totals; drafts and voided documents are marked.
/// </summary>
public sealed class PurchasePrints(ErpPosDbContext db, IDocumentBrandingSource branding)
{
    private static readonly Dictionary<PurchaseDocType, (string En, string Pt)> Titles = new()
    {
        [PurchaseDocType.Quotation] = ("Purchase quotation", "Pedido de cotação"),
        [PurchaseDocType.Proforma] = ("Purchase proforma", "Proforma de compra"),
        [PurchaseDocType.Order] = ("Purchase order", "Encomenda a fornecedor"),
        [PurchaseDocType.GoodsReceived] = ("Goods received", "Guia de recepção"),
        [PurchaseDocType.Bill] = ("Supplier invoice", "Fatura de fornecedor"),
        [PurchaseDocType.BillCredit] = ("Supplier credit note", "Nota de crédito de fornecedor"),
        [PurchaseDocType.DebitNote] = ("Supplier debit note", "Nota de débito de fornecedor"),
    };

    public async Task<RenderedDocument?> PrintAsync(Guid id, CancellationToken ct = default)
    {
        var doc = await db.Set<PurchaseDocument>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null)
        {
            return null;
        }

        var vendor = await db.Set<Vendor>().AsNoTracking().FirstAsync(v => v.Id == doc.VendorId, ct).ConfigureAwait(false);
        var lines = await db.Set<PurchaseLine>().AsNoTracking().Where(l => l.DocumentId == id).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);
        var taxes = await db.Set<PurchaseTax>().AsNoTracking().Where(t => t.DocumentId == id).ToListAsync(ct).ConfigureAwait(false);
        var source = doc.SourceDocumentId is { } sid
            ? await db.Set<PurchaseDocument>().AsNoTracking().Where(d => d.Id == sid).Select(d => d.Number).FirstOrDefaultAsync(ct).ConfigureAwait(false)
            : null;
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var pt = b.Language.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        string W(string en, string p) => pt ? p : en;
        string M(decimal v) => Layouts.Money(v, b.Language);
        string Q(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        var rates = taxes.GroupBy(t => t.LineId).ToDictionary(g => g.Key, g => g.Sum(t => t.RatePercent));
        var received = doc.Type == PurchaseDocType.GoodsReceived;
        var title = pt ? Titles[doc.Type].Pt : Titles[doc.Type].En;

        return Layouts.A4(b, title, doc.Number.Length == 0 ? W("DRAFT", "RASCUNHO") : doc.Number, doc.Date, c => c.Column(col =>
        {
            col.Spacing(3);
            if (doc.Status == PurchaseDocStatus.Voided)
            {
                col.Item().AlignRight().Text(W("VOIDED", "ANULADO")).FontColor(Colors.Red.Medium).Bold();
            }

            col.Item().Row(row =>
            {
                row.RelativeItem().Column(cc =>
                {
                    cc.Item().Text(W("Supplier", "Fornecedor")).FontSize(8).FontColor(Colors.Grey.Darken1);
                    cc.Item().Text(vendor.Name).Bold();
                    if (!string.IsNullOrWhiteSpace(vendor.TaxNumber))
                    {
                        cc.Item().Text($"NUIT: {vendor.TaxNumber}");
                    }

                    if (!string.IsNullOrWhiteSpace(vendor.Address))
                    {
                        cc.Item().Text(vendor.Address);
                    }
                });
                row.ConstantItem(210).Column(cc =>
                {
                    if (!string.IsNullOrWhiteSpace(doc.SupplierReference))
                    {
                        cc.Item().Text($"{W("Supplier ref.", "Ref. fornecedor")}: {doc.SupplierReference}");
                    }

                    if (source is not null)
                    {
                        cc.Item().Text($"{W("From", "Origem")}: {source}");
                    }

                    if (doc.DueDate is { } due)
                    {
                        cc.Item().Text($"{W("Due date", "Vencimento")}: {due:dd/MM/yyyy}").Bold();
                    }
                });
            });

            col.Item().PaddingTop(8).Table(t =>
            {
                t.ColumnsDefinition(cd =>
                {
                    cd.RelativeColumn(4);
                    if (received)
                    {
                        cd.ConstantColumn(70);
                    }

                    cd.ConstantColumn(45);
                    cd.ConstantColumn(70);
                    cd.ConstantColumn(55);
                    cd.ConstantColumn(40);
                    cd.ConstantColumn(80);
                });
                var heads = new List<(string, bool)> { (W("Description", "Descrição"), false) };
                if (received)
                {
                    heads.Add((W("Lot", "Lote"), false));
                }

                heads.AddRange([(W("Qty", "Qtd"), true), (W("Unit cost", "Custo unit."), true), (W("Discount", "Desconto"), true), (W("VAT", "IVA"), true),
                    (W("Total", "Total"), true)]);
                foreach (var (h, right) in heads)
                {
                    var cell = t.Cell().BorderBottom(0.8f).PaddingBottom(2);
                    (right ? cell.AlignRight() : cell).Text(h).Bold();
                }

                foreach (var l in lines)
                {
                    t.Cell().PaddingVertical(2).Text(l.Description);
                    if (received)
                    {
                        t.Cell().PaddingVertical(2).Text(l.LotNo ?? string.Empty);
                    }

                    t.Cell().PaddingVertical(2).AlignRight().Text(Q(l.Qty));
                    t.Cell().PaddingVertical(2).AlignRight().Text(M(l.UnitCost));
                    t.Cell().PaddingVertical(2).AlignRight().Text(l.Discount == 0 ? string.Empty : M(l.Discount));
                    t.Cell().PaddingVertical(2).AlignRight().Text($"{rates.GetValueOrDefault(l.Id):0.##}%");
                    t.Cell().PaddingVertical(2).AlignRight().Text(M(l.Total));
                }
            });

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

            if (!string.IsNullOrWhiteSpace(doc.Note))
            {
                col.Item().PaddingTop(10).Text(doc.Note).FontSize(9).Italic();
            }

            if (received)
            {
                col.Item().PaddingTop(30).Row(r =>
                {
                    r.RelativeItem().Column(s => { s.Item().LineHorizontal(0.5f); s.Item().Text(W("Received by", "Recebido por")).FontSize(8); });
                    r.ConstantItem(40);
                    r.RelativeItem().Column(s => { s.Item().LineHorizontal(0.5f); s.Item().Text(W("Delivered by", "Entregue por")).FontSize(8); });
                });
            }
        }));
    }
}
