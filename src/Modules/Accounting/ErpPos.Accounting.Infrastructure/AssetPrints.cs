using System.Globalization;
using ErpPos.Accounting.Domain;
using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;

namespace ErpPos.Accounting.Infrastructure;

/// <summary>Fixed-asset prints (PHASE-06): #66 asset tag (label), #67 asset register (A4), #68 depreciation schedule (A4).</summary>
public sealed class AssetPrints(ErpPosDbContext db, FixedAssetService assets, IDocumentBrandingSource branding)
{
    /// <summary>Register as of a date: cost, depreciation to date, book value per asset, by category, with totals.</summary>
    public async Task<RenderedDocument> RegisterAsync(DateOnly asOf, CancellationToken ct = default)
    {
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var pt = b.Language.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        string W(string en, string p) => pt ? p : en;
        string M(decimal v) => Layouts.Money(v, b.Language);
        var list = (await db.Set<FixedAsset>().AsNoTracking().Where(a => a.Status != AssetStatus.Draft && a.AcquiredOn <= asOf && (a.DisposedOn == null || a.DisposedOn > asOf))
            .OrderBy(a => a.Number).ToListAsync(ct).ConfigureAwait(false));
        var ids = list.Select(a => a.Id).ToList();
        var depreciated = (await db.Set<AssetDepreciation>().AsNoTracking().Where(d => ids.Contains(d.AssetId) && d.Period <= asOf).Select(d => new { d.AssetId, d.Amount })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(d => d.AssetId).ToDictionary(g => g.Key, g => g.Sum(d => d.Amount));
        var categories = await db.Set<AssetCategory>().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct).ConfigureAwait(false);
        var locations = await db.Set<AssetLocation>().AsNoTracking().ToDictionaryAsync(l => l.Id, l => l.Name, ct).ConfigureAwait(false);
        return Layouts.A4(b, W("Fixed asset register", "Registo de activos fixos"), asOf.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), asOf, c => c.Column(col =>
        {
            foreach (var group in list.GroupBy(a => a.CategoryId))
            {
                col.Item().PaddingTop(8).Text(categories.GetValueOrDefault(group.Key) ?? "?").Bold().FontSize(11);
                col.Item().Table(t =>
                {
                    t.ColumnsDefinition(cd =>
                    {
                        cd.ConstantColumn(55);
                        cd.RelativeColumn();
                        cd.ConstantColumn(70);
                        cd.ConstantColumn(55);
                        cd.ConstantColumn(70);
                        cd.ConstantColumn(70);
                        cd.ConstantColumn(70);
                    });
                    foreach (var (h, right) in new[] { (W("No.", "N.º"), false), (W("Asset", "Activo"), false), (W("Location", "Local"), false), (W("Acquired", "Aquisição"), false),
                                 (W("Cost", "Custo"), true), (W("Depreciation", "Amortizações"), true), (W("Book value", "Valor líquido"), true) })
                    {
                        var cell = t.Cell().BorderBottom(0.8f).PaddingBottom(2);
                        (right ? cell.AlignRight() : cell).Text(h).Bold().FontSize(8);
                    }

                    foreach (var a in group)
                    {
                        var dep = depreciated.GetValueOrDefault(a.Id);
                        t.Cell().PaddingVertical(2).Text(a.Number).FontSize(8);
                        t.Cell().PaddingVertical(2).Text(a.Name).FontSize(8);
                        t.Cell().PaddingVertical(2).Text(a.LocationId is { } l ? locations.GetValueOrDefault(l) ?? "" : "").FontSize(8);
                        t.Cell().PaddingVertical(2).Text(a.AcquiredOn.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)).FontSize(8);
                        t.Cell().PaddingVertical(2).AlignRight().Text(M(a.Cost)).FontSize(8);
                        t.Cell().PaddingVertical(2).AlignRight().Text(M(dep)).FontSize(8);
                        t.Cell().PaddingVertical(2).AlignRight().Text(M(a.Cost - dep)).FontSize(8);
                    }

                    var cost = group.Sum(a => a.Cost);
                    var deps = group.Sum(a => depreciated.GetValueOrDefault(a.Id));
                    t.Cell().ColumnSpan(4).BorderTop(0.5f).PaddingTop(2).Text(W("Total", "Total")).Bold().FontSize(8);
                    t.Cell().BorderTop(0.5f).PaddingTop(2).AlignRight().Text(M(cost)).Bold().FontSize(8);
                    t.Cell().BorderTop(0.5f).PaddingTop(2).AlignRight().Text(M(deps)).Bold().FontSize(8);
                    t.Cell().BorderTop(0.5f).PaddingTop(2).AlignRight().Text(M(cost - deps)).Bold().FontSize(8);
                });
            }

            var all = list.Sum(a => a.Cost);
            var allDep = list.Sum(a => depreciated.GetValueOrDefault(a.Id));
            col.Item().PaddingTop(12).AlignRight()
                .Text($"{W("Cost", "Custo")} {M(all)}   ·   {W("Depreciation", "Amortizações")} {M(allDep)}   ·   {W("Book value", "Valor líquido")} {M(all - allDep)}").Bold();
        }));
    }

    /// <summary>One asset's whole schedule: posted months and the months still to come.</summary>
    public async Task<RenderedDocument?> ScheduleAsync(Guid id, CancellationToken ct = default)
    {
        var d = await assets.GetAsync(id, ct).ConfigureAwait(false);
        if (d is null)
        {
            return null;
        }

        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var pt = b.Language.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        string W(string en, string p) => pt ? p : en;
        string M(decimal v) => Layouts.Money(v, b.Language);
        var a = d.Asset;
        return Layouts.A4(b, W("Depreciation schedule", "Plano de amortizações"), a.Number, a.AcquiredOn, c => c.Column(col =>
        {
            col.Spacing(3);
            col.Item().Text(a.Name).FontSize(13).Bold();
            col.Item().Text($"{W("Category", "Categoria")}: {a.Category}   ·   {W("Serial", "Série")}: {a.SerialNo ?? "—"}   ·   {W("Location", "Local")}: {a.Location ?? "—"}");
            col.Item().Text($"{W("Cost", "Custo")} {M(a.Cost)}   ·   {W("Residual", "Residual")} {M(a.ResidualValue)}   ·   {W("Life", "Vida útil")} {a.LifeMonths} {W("months", "meses")}   ·   {W("Monthly", "Mensal")} {M(a.Monthly)}");
            col.Item().PaddingTop(8).Table(t =>
            {
                t.ColumnsDefinition(cd =>
                {
                    cd.ConstantColumn(70);
                    cd.RelativeColumn();
                    cd.RelativeColumn();
                    cd.RelativeColumn();
                    cd.ConstantColumn(60);
                });
                foreach (var (h, right) in new[] { (W("Month", "Mês"), false), (W("Depreciation", "Amortização"), true), (W("Accumulated", "Acumulado"), true),
                             (W("Book value", "Valor líquido"), true), (W("Posted", "Lançado"), false) })
                {
                    var cell = t.Cell().BorderBottom(0.8f).PaddingBottom(2);
                    (right ? cell.AlignRight() : cell).Text(h).Bold().FontSize(8);
                }

                foreach (var s in d.Schedule)
                {
                    t.Cell().PaddingVertical(1).Text(s.Period.ToString("MM/yyyy", CultureInfo.InvariantCulture)).FontSize(8);
                    t.Cell().PaddingVertical(1).AlignRight().Text(M(s.Amount)).FontSize(8);
                    t.Cell().PaddingVertical(1).AlignRight().Text(M(s.Accumulated)).FontSize(8);
                    t.Cell().PaddingVertical(1).AlignRight().Text(M(s.BookValue)).FontSize(8);
                    t.Cell().PaddingVertical(1).PaddingLeft(6).Text(s.Posted ? "x" : "").FontSize(8);
                }
            });
        }));
    }

    /// <summary>Asset tags on the label printer: name, location and the asset number as a barcode.</summary>
    public async Task<RenderedDocument?> TagsAsync(IReadOnlyList<Guid> ids, CancellationToken ct = default)
    {
        var list = await db.Set<FixedAsset>().AsNoTracking().Where(a => ids.Contains(a.Id)).OrderBy(a => a.Number).ToListAsync(ct).ConfigureAwait(false);
        if (list.Count == 0)
        {
            return null;
        }

        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var locations = await db.Set<AssetLocation>().AsNoTracking().ToDictionaryAsync(l => l.Id, l => l.Name, ct).ConfigureAwait(false);
        return Layouts.Labels(list.Select(a => Layouts.ProductLabel(a.Name, a.LocationId is { } l ? locations.GetValueOrDefault(l) : b.CompanyName, string.Empty, a.Number)).ToList());
    }
}
