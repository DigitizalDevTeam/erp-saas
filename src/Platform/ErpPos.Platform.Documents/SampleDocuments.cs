using QuestPDF.Fluent;
using QuestPDF.Helpers;

namespace ErpPos.Platform.Documents;

/// <summary>
/// Sample A4 invoice and 80 mm receipt with made-up lines, so an admin can check the branding and
/// test printers (Settings → Preview). Marked "SAMPLE" so they can't be mistaken for real documents.
/// </summary>
public static class SampleDocuments
{
    private static readonly (string Name, decimal Qty, decimal Price, decimal TaxPercent)[] Lines =
    [
        ("Arroz 5 kg", 2, 450m, 16m),
        ("Óleo de cozinha 1 L", 3, 185m, 16m),
        ("Pão (unidade)", 10, 12.5m, 0m),
        ("Água mineral 1,5 L", 6, 55m, 16m),
    ];

    /// <summary>Cash handed over in the sample receipt (more than the total, so change is positive).</summary>
    private const decimal Paid = 2500m;

    public static RenderedDocument Create(PaperFormat format, DocumentBranding b)
    {
        ArgumentNullException.ThrowIfNull(b);
        return format switch
        {
            PaperFormat.A4 => Invoice(b),
            PaperFormat.Label => Layouts.Labels([Layouts.ProductLabel("Coca-Cola 330ml", null, Layouts.Money(50, b.Language) + " " + b.Currency, "5449000000996")]),
            _ => Receipt(b),
        };
    }

    private static RenderedDocument Invoice(DocumentBranding b)
    {
        var t = (string key) => DocText.Get(key, b.Language);
        var m = (decimal v) => Layouts.Money(v, b.Language);
        var (sub, tax) = Totals();

        return Layouts.A4(b, t("invoice"), "FT00000", DateOnly.FromDateTime(DateTime.Today), c => c.Column(col =>
        {
            col.Item().PaddingBottom(8).Text(t("sample")).FontColor(Colors.Red.Medium).Bold();

            col.Item().PaddingBottom(10).Text(txt =>
            {
                txt.Span($"{t("customer")}: ").SemiBold();
                txt.Span("Cliente Exemplo, Lda — NUIT 400000001");
            });

            col.Item().Table(table =>
            {
                table.ColumnsDefinition(cd =>
                {
                    cd.RelativeColumn(6);
                    cd.RelativeColumn(1.4f);
                    cd.RelativeColumn(2);
                    cd.RelativeColumn(1.4f);
                    cd.RelativeColumn(2.2f);
                });

                // Header row repeats on every page.
                table.Header(h =>
                {
                    foreach (var (key, right) in new[] { ("description", false), ("qty", true), ("unitPrice", true), ("tax", true), ("total", true) })
                    {
                        var cell = h.Cell().Background(b.AccentColor).PaddingVertical(4).PaddingHorizontal(5);
                        (right ? cell.AlignRight() : cell).Text(t(key)).FontColor(Colors.White).SemiBold();
                    }
                });

                var even = false;
                foreach (var (name, qty, price, taxPct) in Lines)
                {
                    var bg = even ? Colors.Grey.Lighten4 : Colors.White;
                    even = !even;
                    table.Cell().Background(bg).PaddingVertical(4).PaddingHorizontal(5).Text(name);
                    table.Cell().Background(bg).PaddingVertical(4).PaddingHorizontal(5).AlignRight().Text(qty.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
                    table.Cell().Background(bg).PaddingVertical(4).PaddingHorizontal(5).AlignRight().Text(m(price));
                    table.Cell().Background(bg).PaddingVertical(4).PaddingHorizontal(5).AlignRight().Text($"{taxPct:0}%");
                    table.Cell().Background(bg).PaddingVertical(4).PaddingHorizontal(5).AlignRight().Text(m(qty * price));
                }
            });

            col.Item().PaddingTop(10).AlignRight().Width(70, QuestPDF.Infrastructure.Unit.Millimetre).Column(totals =>
            {
                totals.Item().Row(r => { r.RelativeItem().Text(t("subtotal")); r.AutoItem().Text(m(sub)); });
                totals.Item().Row(r => { r.RelativeItem().Text(t("taxTotal")); r.AutoItem().Text(m(tax)); });
                totals.Item().PaddingTop(4).BorderTop(1).BorderColor(b.AccentColor).PaddingTop(4).Row(r =>
                {
                    r.RelativeItem().Text(t("grandTotal")).Bold();
                    r.AutoItem().Text($"{m(sub + tax)} {b.Currency}").Bold();
                });
            });
        }));
    }

    private static RenderedDocument Receipt(DocumentBranding b)
    {
        var t = (string key) => DocText.Get(key, b.Language);
        var m = (decimal v) => Layouts.Money(v, b.Language);
        var (sub, tax) = Totals();
        var total = sub + tax;

        return Layouts.Roll80(b, t("receipt"), "#PDV1-00000", DateTime.Now, c => c.Column(col =>
        {
            col.Item().AlignCenter().Text(t("sample")).FontSize(7.5f).Bold();
            foreach (var (name, qty, price, taxPct) in Lines)
            {
                col.Item().PaddingTop(3).Text(name);
                col.Item().Row(r =>
                {
                    r.RelativeItem().Text($"  {qty:0.##} x {m(price)}  ({taxPct:0}%)").FontSize(8);
                    r.AutoItem().Text(m(qty * price));
                });
            }

            col.Item().PaddingVertical(4).LineHorizontal(0.5f);
            col.Item().Row(r => { r.RelativeItem().Text(t("subtotal")); r.AutoItem().Text(m(sub)); });
            col.Item().Row(r => { r.RelativeItem().Text(t("taxTotal")); r.AutoItem().Text(m(tax)); });
            col.Item().PaddingTop(2).Row(r =>
            {
                r.RelativeItem().Text(t("total")).FontSize(12).Bold();
                r.AutoItem().Text($"{m(total)} {b.Currency}").FontSize(12).Bold();
            });
            col.Item().PaddingTop(3).Row(r => { r.RelativeItem().Text(t("paid")); r.AutoItem().Text(m(Paid)); });
            col.Item().Row(r => { r.RelativeItem().Text(t("change")); r.AutoItem().Text(m(Paid - total)); });
            col.Item().PaddingTop(3).Text($"{t("cashier")}: Exemplo").FontSize(7.5f);
        }));
    }

    private static (decimal Sub, decimal Tax) Totals()
    {
        var sub = Lines.Sum(l => l.Qty * l.Price);
        var tax = Lines.Sum(l => decimal.Round(l.Qty * l.Price * l.TaxPercent / 100m, 2, MidpointRounding.AwayFromZero));
        return (sub, tax);
    }
}
