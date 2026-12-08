using ErpPos.Platform.Documents;
using ErpPos.Sales.Contracts;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace ErpPos.Sales.Infrastructure;

/// <summary>80 mm till slips (#25 shift X / Z, #26 end of day), rendered on the Hub in the language of the PC asking.</summary>
public sealed class ShiftPrints(IDocumentBrandingSource branding)
{
    public async Task<RenderedDocument> ShiftAsync(ShiftReportDto r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        string T(string key) => DocText.Get(key, b.Language);
        var closed = r.Shift.Status == 1;
        return Layouts.Roll80(b, T(closed ? "shiftZ" : "shiftX"), r.Shift.Number, (r.Shift.ClosedAtUtc ?? DateTime.UtcNow).ToLocalTime(), c => c.Column(col =>
        {
            ShiftBody(col, r, b, T);
            col.Item().AlignCenter().PaddingTop(4).Text(T("computerProcessed")).FontSize(7).FontColor(Colors.Grey.Darken1);
        }));
    }

    public async Task<RenderedDocument> DayAsync(DaySummaryDto d, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(d);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        string T(string key) => DocText.Get(key, b.Language);
        string M(decimal v) => Layouts.Money(v, b.Language);
        return Layouts.Roll80(b, T("endOfDay"), d.BusinessDate.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture), DateTime.Now, c => c.Column(col =>
        {
            col.Item().Text($"{T("branch")}: {d.Branch}").SemiBold();
            if (!d.Closed)
            {
                col.Item().AlignCenter().Text(T("dayOpen")).Bold();
            }

            Rule(col);
            Row(col, $"{T("salesCount")} ({d.SalesCount})", M(d.SalesTotal), bold: true);
            Row(col, $"  {T("creditSales")}", M(d.CreditSales));
            Row(col, T("returns"), M(-d.Returns));
            Methods(col, d.ByMethod, T, M);
            Rule(col);
            Row(col, T("expected"), M(d.Expected));
            Row(col, T("counted"), M(d.Counted));
            Row(col, T("difference"), M(d.Difference), bold: d.Difference != 0);
            Rule(col);
            col.Item().Text(T("shifts")).SemiBold();
            foreach (var s in d.Shifts)
            {
                Row(col, $"{s.Shift.Number} · {s.Till} · {s.OpenedBy}", M(s.SalesTotal));
                if (s.Shift.Status == 1 && s.Shift.Difference != 0)
                {
                    Row(col, $"  {T("difference")}", M(s.Shift.Difference));
                }
            }

            col.Item().AlignCenter().PaddingTop(4).Text(T("computerProcessed")).FontSize(7).FontColor(Colors.Grey.Darken1);
        }));
    }

    private static void ShiftBody(ColumnDescriptor col, ShiftReportDto r, DocumentBranding b, Func<string, string> t)
    {
        string M(decimal v) => Layouts.Money(v, b.Language);
        var s = r.Shift;
        col.Item().Text($"{t("till")}: {r.Till}").SemiBold();
        col.Item().Text($"{t("opened")}: {s.OpenedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm} · {r.OpenedBy}").FontSize(7.5f);
        if (s.ClosedAtUtc is { } closedAt)
        {
            col.Item().Text($"{t("closed")}: {closedAt.ToLocalTime():dd/MM/yyyy HH:mm} · {r.ClosedBy}").FontSize(7.5f);
        }

        Rule(col);
        Row(col, $"{t("salesCount")} ({r.SalesCount})", M(r.SalesTotal), bold: true);
        Row(col, $"  {t("creditSales")}", M(r.CreditSales));
        Row(col, $"{t("returns")} ({r.ReturnCount})", M(-r.Returns));
        Row(col, $"{t("voids")} ({r.VoidCount})", M(r.VoidTotal));
        Row(col, t("discounts"), M(r.Discounts));
        Row(col, t("tip"), M(r.Tips));
        Row(col, t("internalCost"), M(r.InternalCost));
        Methods(col, r.ByMethod, t, M);
        Rule(col);
        col.Item().Text(t("drawer")).SemiBold();
        Row(col, t("openingFloat"), M(r.Cash.OpeningFloat));
        Row(col, t("cashSales"), M(r.Cash.CashSales));
        Row(col, t("cashRefunds"), M(-r.Cash.CashRefunds));
        Row(col, t("cashIn"), M(r.Cash.CashIn));
        Row(col, t("cashDrop"), M(-r.Cash.CashDrops));
        Row(col, t("expenses"), M(-r.Cash.Expenses));
        Row(col, t("expected"), M(s.Status == 1 ? s.ExpectedCash : r.Cash.Expected), bold: true);
        if (s.Status == 1)
        {
            Row(col, t("counted"), M(s.CountedCash), bold: true);
            Row(col, t("difference"), M(s.Difference), bold: s.Difference != 0);
            if (s.Note is { } note)
            {
                col.Item().Text($"{t("note")}: {note}").FontSize(7.5f);
            }
        }

        foreach (var m in r.Cash.Movements.Where(m => m.Kind is 4 or 5 or 6))
        {
            col.Item().Text($"  {m.PostedAtUtc.ToLocalTime():HH:mm} {t("cashMove_" + m.Kind)} {M(m.Amount)} {m.Category} {m.Note}".TrimEnd()).FontSize(7f);
        }
    }

    private static void Methods(ColumnDescriptor col, IReadOnlyList<MethodTotal> methods, Func<string, string> t, Func<decimal, string> m)
    {
        if (methods.Count == 0)
        {
            return;
        }

        Rule(col);
        col.Item().Text(t("byMethod")).SemiBold();
        foreach (var x in methods)
        {
            Row(col, $"{x.Method} ({x.Count})", m(x.Amount));
        }
    }

    private static void Rule(ColumnDescriptor col) => col.Item().PaddingVertical(3).LineHorizontal(0.5f);

    private static void Row(ColumnDescriptor col, string label, string value, bool bold = false) => col.Item().Row(r =>
    {
        var left = r.RelativeItem().Text(label).FontSize(8.5f);
        var right = r.AutoItem().Text(value).FontSize(8.5f);
        if (bold)
        {
            left.SemiBold();
            right.SemiBold();
        }
    });
}
