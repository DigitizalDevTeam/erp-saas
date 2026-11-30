using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Domain;
using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using ErpPos.Settings.Domain;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;

namespace ErpPos.Accounting.Infrastructure;

/// <summary>
/// VAT return (Modelo A, #58) and tax summary (#49) read from the ledger's tax lines — the same
/// lines the books carry, so the return and the VAT accounts always agree (fixes A6). erp-saas
/// summed account-code prefixes and had to exclude settlement journals by text patterns.
/// </summary>
public sealed class VatService(ErpPosDbContext db, IDocumentBrandingSource branding)
{
    /// <summary>Output VAT per tax code over the period: base and tax, net of returns and voids.</summary>
    public async Task<TaxSummaryDto> TaxSummaryAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var resolver = await MappingResolver.LoadAsync(db, ct).ConfigureAwait(false);
        var outputAccounts = resolver.AccountsFor(MappingKeys.SalesVatOutput).ToList();
        var lines = await db.Set<JournalLine>().AsNoTracking()
            .Where(l => l.TaxCodeId != null && l.Date >= from && l.Date <= to && outputAccounts.Contains(l.AccountId))
            .GroupBy(l => l.TaxCodeId!.Value)
            .Select(g => new { Id = g.Key, Base = -g.Sum(l => l.TaxBase ?? 0), Tax = g.Sum(l => l.Credit - l.Debit), Lines = g.Count(), Code = g.Max(l => l.Description) })
            .ToListAsync(ct).ConfigureAwait(false);

        var ids = lines.Select(l => l.Id).ToList();
        var codes = db.Model.FindEntityType(typeof(TaxCode)) is null
            ? []
            : await db.Set<TaxCode>().AsNoTracking().Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct).ConfigureAwait(false);
        var rows = lines.Select(l =>
        {
            var code = codes.GetValueOrDefault(l.Id);
            var rate = code?.RatePercent ?? (l.Base == 0 ? 0 : Math.Round(l.Tax / l.Base * 100, 2));
            return new TaxSummaryRowDto(l.Id, code?.Code ?? l.Code ?? "?", code?.Name ?? l.Code ?? "?", rate, l.Base, l.Tax, l.Lines);
        }).OrderByDescending(r => r.RatePercent).ThenBy(r => r.Code, StringComparer.Ordinal).ToList();
        return new TaxSummaryDto(from, to, rows, rows.Sum(r => r.Base), rows.Sum(r => r.Tax));
    }

    /// <summary>Deductible VAT from the ledger's input tax lines: on stock products (box 06) and on everything else (box 07).</summary>
    public async Task<(decimal Stock, decimal Other)> InputVatAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var resolver = await MappingResolver.LoadAsync(db, ct).ConfigureAwait(false);
        var inputAccounts = resolver.AccountsFor(MappingKeys.PurchasesVatInput).ToList();
        var lines = await db.Set<JournalLine>().AsNoTracking()
            .Where(l => l.TaxCodeId != null && l.Date >= from && l.Date <= to && inputAccounts.Contains(l.AccountId))
            .Select(l => new { l.ProductId, Vat = l.Debit - l.Credit }).ToListAsync(ct).ConfigureAwait(false);
        var productIds = lines.Where(l => l.ProductId != null).Select(l => l.ProductId!.Value).Distinct().ToList();
        var stocked = db.Model.FindEntityType(typeof(ErpPos.Inventory.Domain.Product)) is null
            ? []
            : await db.Set<ErpPos.Inventory.Domain.Product>().AsNoTracking().Where(p => productIds.Contains(p.Id) && p.TrackStock).Select(p => p.Id)
                .ToListAsync(ct).ConfigureAwait(false);
        var stock = lines.Where(l => l.ProductId is { } p && stocked.Contains(p)).Sum(l => l.Vat);
        return (stock, lines.Sum(l => l.Vat) - stock);
    }

    /// <summary>The monthly return: boxes 01–21 (same arithmetic as erp-saas, sales boxes from the ledger tax lines).</summary>
    public async Task<VatReturnDto> ModeloAAsync(VatReturnRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var from = new DateOnly(r.Year, Math.Clamp(r.Month, 1, 12), 1);
        var to = from.AddMonths(1).AddDays(-1);
        var summary = await TaxSummaryAsync(from, to, ct).ConfigureAwait(false);
        var input = await InputVatAsync(from, to, ct).ConfigureAwait(false);

        static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
        static decimal M(decimal? v) => R(v ?? 0);
        var f = new Dictionary<string, decimal>
        {
            ["01"] = R(summary.Rows.Where(x => x.RatePercent > 0).Sum(x => x.Base)),
            ["02"] = R(summary.Rows.Sum(x => x.Tax)),
            ["03"] = r.F03 is { } f03 ? R(f03) : R(summary.Rows.Where(x => x.RatePercent == 0).Sum(x => x.Base)),
            ["04"] = M(r.F04),
            ["05"] = M(r.F05),
            ["06"] = r.F06 is { } f06 ? R(f06) : R(input.Stock),
            ["07"] = r.F07 is { } f07 ? R(f07) : R(input.Other),
            ["08"] = M(r.F08),
            ["09"] = M(r.F09),
            ["10"] = M(r.F10),
        };
        f["11"] = f["01"] + f["03"] + f["04"];
        f["12"] = f["05"] + f["06"] + f["07"] + f["08"] + f["09"];
        f["13"] = f["02"] + f["10"];
        f["14"] = Math.Max(0, f["13"] - f["12"]);
        f["15"] = Math.Max(0, f["12"] - f["13"]);
        f["16"] = r.InsideDeadline ? Math.Min(M(r.F16), f["15"]) : 0;
        f["17"] = Math.Max(0, f["15"] - f["16"]);
        f["18"] = f["14"];
        f["19"] = M(r.F19);
        f["20"] = f["18"] + f["19"];
        f["21"] = f["17"];
        return new VatReturnDto(r.Year, from.Month, r.InsideDeadline, from, to, f, summary.Rows);
    }

    // ---- prints ------------------------------------------------------------------------------

    /// <summary>Box texts (Portuguese form wording; to confirm against the official Modelo A with the accountant).</summary>
    private static readonly Dictionary<string, (string En, string Pt)> Boxes = new()
    {
        ["01"] = ("Taxable sales of goods and services (taxable amount)", "Transmissões de bens e prestações de serviços tributáveis (valor tributável)"),
        ["02"] = ("VAT charged", "Imposto liquidado"),
        ["03"] = ("Exempt operations with right to deduct", "Operações isentas com direito à dedução"),
        ["04"] = ("Exempt operations without right to deduct / not taxed", "Operações isentas sem direito à dedução / não tributadas"),
        ["05"] = ("Deductible VAT – fixed assets", "IVA dedutível – imobilizado"),
        ["06"] = ("Deductible VAT – stock", "IVA dedutível – existências"),
        ["07"] = ("Deductible VAT – other goods and services", "IVA dedutível – outros bens e serviços"),
        ["08"] = ("Adjustments in favour of the taxpayer", "Regularizações a favor do sujeito passivo"),
        ["09"] = ("Other adjustments in favour of the taxpayer", "Outras regularizações a favor do sujeito passivo"),
        ["10"] = ("Adjustments in favour of the State", "Regularizações a favor do Estado"),
        ["11"] = ("Total operations (01 + 03 + 04)", "Total das operações (01 + 03 + 04)"),
        ["12"] = ("Total deductible VAT (05 to 09)", "Total do imposto dedutível (05 a 09)"),
        ["13"] = ("Total VAT in favour of the State (02 + 10)", "Total do imposto a favor do Estado (02 + 10)"),
        ["14"] = ("VAT to pay (13 − 12)", "Imposto a entregar (13 − 12)"),
        ["15"] = ("VAT credit (12 − 13)", "Crédito de imposto (12 − 13)"),
        ["16"] = ("Refund requested", "Reembolso pedido"),
        ["17"] = ("Credit carried forward (15 − 16)", "Crédito a transportar (15 − 16)"),
        ["18"] = ("VAT payable (14)", "Imposto a pagar (14)"),
        ["19"] = ("Interest and fines", "Juros e multas"),
        ["20"] = ("Total to pay (18 + 19)", "Total a pagar (18 + 19)"),
        ["21"] = ("Credit to report (17)", "Crédito a reportar (17)"),
    };

    private static string Word(string en, string pt, string language) => language.StartsWith("pt", StringComparison.OrdinalIgnoreCase) ? pt : en;

    public async Task<RenderedDocument> ModeloAPrintAsync(VatReturnRequest r, CancellationToken ct = default)
    {
        var vat = await ModeloAAsync(r, ct).ConfigureAwait(false);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var lang = b.Language;
        var period = $"{vat.Month:00} / {vat.Year}";
        return Layouts.A4(b, Word("VAT return – Modelo A", "Declaração periódica de IVA – Modelo A", lang), period, vat.To, c => c.Column(col =>
        {
            col.Spacing(4);
            col.Item().Text(t =>
            {
                t.Span(Word("Period: ", "Período: ", lang)).Bold();
                t.Span(period + "    ");
                t.Span(Word("Filed: ", "Entrega: ", lang)).Bold();
                t.Span(vat.InsideDeadline ? Word("within the deadline", "dentro do prazo", lang) : Word("after the deadline", "fora do prazo", lang));
            });
            col.Item().PaddingTop(6).Table(table =>
            {
                table.ColumnsDefinition(cd =>
                {
                    cd.ConstantColumn(34);
                    cd.RelativeColumn();
                    cd.ConstantColumn(110);
                });
                foreach (var box in VatBoxes.All)
                {
                    var total = box is "11" or "12" or "13" or "14" or "15" or "20";
                    table.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten1).PaddingVertical(3).Text(box).Bold();
                    var text = table.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten1).PaddingVertical(3).Text(Word(Boxes[box].En, Boxes[box].Pt, lang));
                    var amount = table.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten1).PaddingVertical(3).AlignRight()
                        .Text(Layouts.Money(vat.Fields[box], lang));
                    if (total)
                    {
                        text.Bold();
                        amount.Bold();
                    }
                }
            });
            TaxTable(col, vat.Output, lang, Word("Output VAT by tax code (from the ledger)", "IVA liquidado por taxa (do razão)", lang));
            col.Item().PaddingTop(10).Text(Word(
                "Boxes 01–03 come from the ledger's tax lines. Deductible VAT (05–07) and adjustments are typed until purchases are in the system.",
                "Os campos 01–03 vêm das linhas de imposto do razão. O IVA dedutível (05–07) e as regularizações são indicados até as compras estarem no sistema.",
                lang)).FontSize(8).Italic();
        }));
    }

    public async Task<RenderedDocument> TaxSummaryPrintAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var s = await TaxSummaryAsync(from, to, ct).ConfigureAwait(false);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var lang = b.Language;
        return Layouts.A4(b, Word("Tax summary", "Resumo de impostos", lang), $"{from:dd/MM/yyyy} – {to:dd/MM/yyyy}", to, c => c.Column(col =>
            TaxTable(col, s.Rows, lang, Word("Output VAT by tax code", "IVA liquidado por taxa", lang))));
    }

    private static void TaxTable(QuestPDF.Fluent.ColumnDescriptor col, IReadOnlyList<TaxSummaryRowDto> rows, string lang, string title)
    {
        col.Item().PaddingTop(10).Text(title).FontSize(11).Bold();
        col.Item().Table(table =>
        {
            table.ColumnsDefinition(cd =>
            {
                cd.ConstantColumn(60);
                cd.RelativeColumn();
                cd.ConstantColumn(50);
                cd.ConstantColumn(90);
                cd.ConstantColumn(90);
            });
            foreach (var (h, right) in new[] { (Word("Code", "Código", lang), false), (Word("Tax", "Imposto", lang), false), (Word("Rate", "Taxa", lang), true),
                         (Word("Base", "Base", lang), true), (Word("VAT", "IVA", lang), true) })
            {
                var cell = table.Cell().BorderBottom(0.8f).PaddingBottom(2);
                (right ? cell.AlignRight() : cell).Text(h).Bold();
            }

            foreach (var r in rows)
            {
                table.Cell().PaddingVertical(2).Text(r.Code);
                table.Cell().PaddingVertical(2).Text(r.Name);
                table.Cell().PaddingVertical(2).AlignRight().Text($"{r.RatePercent:0.##} %");
                table.Cell().PaddingVertical(2).AlignRight().Text(Layouts.Money(r.Base, lang));
                table.Cell().PaddingVertical(2).AlignRight().Text(Layouts.Money(r.Tax, lang));
            }

            table.Cell().ColumnSpan(3).PaddingTop(3).AlignRight().Text(Word("Total", "Total", lang)).Bold();
            table.Cell().PaddingTop(3).AlignRight().Text(Layouts.Money(rows.Sum(r => r.Base), lang)).Bold();
            table.Cell().PaddingTop(3).AlignRight().Text(Layouts.Money(rows.Sum(r => r.Tax), lang)).Bold();
        });
    }
}
