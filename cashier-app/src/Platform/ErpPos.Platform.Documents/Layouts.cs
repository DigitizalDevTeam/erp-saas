using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace ErpPos.Platform.Documents;

/// <summary>
/// The shared document design system (PRINT-DOCUMENTS "Quality rules"): every A4 document uses the
/// same header, title band, typography and footer; every 80 mm slip uses the same receipt frame.
/// Each module only supplies its content.
/// </summary>
public static class Layouts
{
    /// <summary>Lato ships inside QuestPDF and is embedded in every PDF, so documents look the same on every PC (no system fonts).</summary>
    public const string Font = "Lato";

    static Layouts()
    {
        // Community licence (free under QuestPDF's revenue limit) — confirm before release (AUDIT D27).
        QuestPDF.Settings.License = LicenseType.Community;
    }

    /// <summary>A4 document: logo + company block, accent title band, content, footer with page x of y.</summary>
    public static RenderedDocument A4(DocumentBranding b, string title, string number, DateOnly date, Action<IContainer> content)
    {
        ArgumentNullException.ThrowIfNull(b);
        var t = (string key) => DocText.Get(key, b.Language);

        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(16, Unit.Millimetre);
            page.DefaultTextStyle(x => x.FontFamily(Font).FontSize(9.5f).FontColor(Colors.Grey.Darken4));

            page.Header().Column(col =>
            {
                col.Item().Row(row =>
                {
                    if (b.Logo is { Length: > 0 })
                    {
                        row.ConstantItem(55, Unit.Millimetre).Height(22, Unit.Millimetre).AlignLeft().AlignMiddle().Image(b.Logo).FitArea();
                    }

                    row.RelativeItem().AlignRight().Column(c =>
                    {
                        c.Item().AlignRight().Text(b.CompanyName).FontSize(13).Bold();
                        if (b.TaxNumber is not null)
                        {
                            c.Item().AlignRight().Text($"{t("taxNumber")}: {b.TaxNumber}");
                        }

                        foreach (var line in new[] { b.Address, b.Phone, b.Email, b.Website }.Where(l => !string.IsNullOrWhiteSpace(l)))
                        {
                            c.Item().AlignRight().Text(line!).FontColor(Colors.Grey.Darken1);
                        }
                    });
                });

                col.Item().PaddingTop(10).Background(b.AccentColor).PaddingVertical(6).PaddingHorizontal(10).Row(row =>
                {
                    row.RelativeItem().Text(title).FontSize(14).Bold().FontColor(Colors.White);
                    row.AutoItem().AlignRight().AlignMiddle().Text(txt =>
                    {
                        // Lists and reports have no number: only the date is shown.
                        if (!string.IsNullOrEmpty(number))
                        {
                            txt.Span($"{t("number")}: ").FontColor(Colors.White);
                            txt.Span(number + "    ").Bold().FontColor(Colors.White);
                        }

                        txt.Span($"{t("date")}: {date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}").FontColor(Colors.White);
                    });
                });
            });

            page.Content().PaddingVertical(10).Element(content);

            page.Footer().Column(col =>
            {
                col.Item().LineHorizontal(0.5f).LineColor(Colors.Grey.Lighten1);
                col.Item().PaddingTop(4).Row(row =>
                {
                    row.RelativeItem().Text(b.Footer ?? string.Empty).FontSize(8).FontColor(Colors.Grey.Darken1);
                    row.AutoItem().AlignRight().Text(txt =>
                    {
                        txt.DefaultTextStyle(x => x.FontSize(8).FontColor(Colors.Grey.Darken1));
                        txt.Span($"{t("page")} ");
                        txt.CurrentPageNumber();
                        txt.Span($" {t("of")} ");
                        txt.TotalPages();
                    });
                });
            });
        })).Render();
    }

    /// <summary>
    /// 80 mm roll slip (72 mm printable): centred logo and company, content, footer. The page grows
    /// with the content, so no paper is wasted.
    /// </summary>
    public static RenderedDocument Roll80(DocumentBranding b, string title, string number, DateTime when, Action<IContainer> content)
    {
        ArgumentNullException.ThrowIfNull(b);
        var t = (string key) => DocText.Get(key, b.Language);

        return Document.Create(doc => doc.Page(page =>
        {
            page.ContinuousSize(80, Unit.Millimetre);
            page.MarginHorizontal(4, Unit.Millimetre);
            page.MarginVertical(5, Unit.Millimetre);
            page.DefaultTextStyle(x => x.FontFamily(Font).FontSize(8.5f).FontColor(Colors.Black));

            page.Content().Column(col =>
            {
                if (b.Logo is { Length: > 0 })
                {
                    col.Item().AlignCenter().Height(16, Unit.Millimetre).Image(b.Logo).FitArea();
                }

                col.Item().PaddingTop(2).AlignCenter().Text(b.CompanyName).FontSize(11).Bold();
                if (b.TaxNumber is not null)
                {
                    col.Item().AlignCenter().Text($"{t("taxNumber")}: {b.TaxNumber}");
                }

                if (b.Address is not null)
                {
                    col.Item().AlignCenter().Text(b.Address).FontSize(7.5f);
                }

                col.Item().PaddingVertical(4).LineHorizontal(0.5f);
                col.Item().AlignCenter().Text(title).FontSize(10).Bold();
                col.Item().AlignCenter().Text($"{number}   {when:dd/MM/yyyy HH:mm}");
                col.Item().PaddingVertical(4).LineHorizontal(0.5f);
                col.Item().Element(content);
                col.Item().PaddingTop(6).AlignCenter().Text(b.Footer ?? t("thanks")).FontSize(8);
            });
        })).Render();
    }

    /// <summary>Product label size (PRINT-DOCUMENTS: one fixed size, set up once on the label printer).</summary>
    public const float LabelWidthMm = 50;

    public const float LabelHeightMm = 30;

    /// <summary>Labels: one page per label, at the fixed label size, so label printers feed one label per page.</summary>
    public static RenderedDocument Labels(IReadOnlyList<Action<IContainer>> labels)
    {
        ArgumentNullException.ThrowIfNull(labels);
        return Document.Create(doc =>
        {
            foreach (var label in labels)
            {
                doc.Page(page =>
                {
                    page.Size(LabelWidthMm, LabelHeightMm, Unit.Millimetre);
                    page.Margin(2, Unit.Millimetre);
                    page.DefaultTextStyle(x => x.FontFamily(Font).FontSize(7).FontColor(Colors.Black));
                    page.Content().Element(label);
                });
            }
        }).Render();
    }

    /// <summary>The product label: name, variant, price and a Code 128 barcode with its text.</summary>
    public static Action<IContainer> ProductLabel(string name, string? variant, string price, string code) => c => c.Column(col =>
    {
        col.Item().Height(7, Unit.Millimetre).Text(name).FontSize(7.5f).Bold().ClampLines(2);
        col.Item().Row(row =>
        {
            row.RelativeItem().AlignBottom().Text(variant ?? string.Empty).FontSize(6.5f);
            row.AutoItem().Text(price).FontSize(10).Bold();
        });
        if (Code128.CanEncode(code))
        {
            // 0.33 mm per module reads well on handheld scanners; long codes shrink to fit the label.
            var width = Math.Min(LabelWidthMm - 4, Code128.Modules(code) * 0.33f);
            // The SVG keeps its proportions, so it is drawn at the box's proportions to fill it.
            var height = (int)Math.Round(Code128.Modules(code) * 9 / width);
            col.Item().PaddingTop(1).AlignCenter().Width(width, Unit.Millimetre).Height(9, Unit.Millimetre).Svg(Code128.Svg(code, height));
        }

        col.Item().AlignCenter().Text(code).FontSize(6.5f);
    });

    /// <summary>Money as printed on documents: 1 234,56 (pt) / 1,234.56 (en), always 2 decimals.</summary>
    public static string Money(decimal amount, string language) =>
        amount.ToString("N2", CultureInfo.GetCultureInfo(language == "en" ? "en-GB" : "pt-PT"));
}
