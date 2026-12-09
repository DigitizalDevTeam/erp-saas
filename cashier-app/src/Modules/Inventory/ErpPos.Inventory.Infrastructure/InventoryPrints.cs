using System.Globalization;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using PdfUnit = QuestPDF.Infrastructure.Unit;
using Unit = ErpPos.Inventory.Domain.Unit;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>
/// Inventory prints (PRODUCTS-INVENTORY "Prints"): stock list, receipt / adjustment, transfer note,
/// count sheet and product labels. Rendered on the Hub with the shared layouts, in the company
/// document language. Each method gets the warehouses the user may see and returns null for a
/// document outside them.
/// </summary>
public sealed class InventoryPrints(ErpPosDbContext db, StockDocumentService docs, TransferService transfers, CountService counts,
    IDocumentBrandingSource branding, IClock clock)
{
    private const float Border = 0.5f;

    // ---- stock list ---------------------------------------------------------------------------

    public async Task<RenderedDocument> StockListAsync(IReadOnlyCollection<Guid> warehouses, bool singleWarehouse, string? search, CancellationToken ct = default)
    {
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var rows = await docs.StockAsync(warehouses, search, onlyWithStock: true, ct).ConfigureAwait(false);
        string T(string key) => DocText.Get(key, b.Language);
        var today = DateOnly.FromDateTime(clock.UtcNow.ToLocalTime().DateTime);
        var scope = singleWarehouse && rows.Count > 0 ? rows[0].Warehouse : T("allWarehouses");

        return Layouts.A4(b, T("stockList"), string.Empty, today, c => c.Column(col =>
        {
            Facts(col, (T("warehouse"), scope));
            if (!string.IsNullOrWhiteSpace(search))
            {
                Facts(col, (T("filter"), search));
            }

            foreach (var group in rows.GroupBy(r => r.Warehouse).OrderBy(g => g.Key, StringComparer.CurrentCulture))
            {
                col.Item().PaddingTop(4).PaddingBottom(2).Text(group.Key).FontSize(11).Bold();
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(cd =>
                    {
                        cd.ConstantColumn(60);
                        cd.RelativeColumn(3);
                        cd.RelativeColumn(1.4f);
                        cd.ConstantColumn(55);
                        cd.ConstantColumn(30);
                        cd.ConstantColumn(60);
                        cd.ConstantColumn(70);
                    });
                    Header(table, T("code"), T("product"), T("variant"), (T("qty"), true), T("unit"), (T("avgCost"), true), (T("value"), true));
                    foreach (var r in group.OrderBy(r => r.Product, StringComparer.CurrentCulture).ThenBy(r => r.Variant, StringComparer.CurrentCulture))
                    {
                        Cell(table, r.ProductCode);
                        Cell(table, r.Product);
                        Cell(table, r.Variant ?? string.Empty);
                        Cell(table, Qty(r.QtyOnHand), right: true);
                        Cell(table, r.Unit);
                        Cell(table, Layouts.Money(r.AvgCost, b.Language), right: true);
                        Cell(table, Layouts.Money(r.Value, b.Language), right: true);
                    }

                    table.Cell().ColumnSpan(6).PaddingTop(3).AlignRight().Text(T("total")).Bold();
                    table.Cell().PaddingTop(3).AlignRight().Text(Layouts.Money(group.Sum(r => r.Value), b.Language)).Bold();
                });
            }

            if (rows.Select(r => r.Warehouse).Distinct().Count() > 1)
            {
                col.Item().PaddingTop(8).AlignRight().Text($"{T("total")}: {Layouts.Money(rows.Sum(r => r.Value), b.Language)}").FontSize(11).Bold();
            }
        }));
    }

    // ---- receipts and adjustments -------------------------------------------------------------

    public async Task<RenderedDocument?> ReceiptAsync(Guid id, IReadOnlyCollection<Guid> allowed, CancellationToken ct = default)
    {
        var doc = await db.Set<StockReceipt>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || !allowed.Contains(doc.WarehouseId))
        {
            return null;
        }

        var lines = await db.Set<StockReceiptLine>().AsNoTracking().Where(l => l.ReceiptId == id).OrderBy(l => l.CreatedAtUtc).ToListAsync(ct).ConfigureAwait(false);
        var names = await NamesAsync(lines.Select(l => (l.ProductId, l.VariantId)), ct).ConfigureAwait(false);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        string T(string key) => DocText.Get(key, b.Language);
        var warehouse = await WarehouseNameAsync(doc.WarehouseId, ct).ConfigureAwait(false);

        return Layouts.A4(b, T("receipt_" + (int)doc.Kind), doc.Number, doc.Date, c => c.Column(col =>
        {
            Voided(col, doc.VoidedAtUtc is not null, T);
            Facts(col, (T("warehouse"), warehouse), (T("note"), doc.Note));
            col.Item().PaddingTop(8).Table(table =>
            {
                table.ColumnsDefinition(cd =>
                {
                    cd.ConstantColumn(60);
                    cd.RelativeColumn(3);
                    cd.RelativeColumn(1.6f);
                    cd.ConstantColumn(55);
                    cd.ConstantColumn(30);
                    cd.ConstantColumn(60);
                    cd.ConstantColumn(70);
                });
                Header(table, T("code"), T("product"), $"{T("lot")} / {T("serials")}", (T("qty"), true), T("unit"), (T("unitCost"), true), (T("value"), true));
                foreach (var l in lines)
                {
                    var n = names[(l.ProductId, l.VariantId)];
                    Cell(table, n.Code);
                    Cell(table, n.Name);
                    Cell(table, LotText(l.LotNo, l.ExpiryDate, l.Serials, T));
                    Cell(table, Qty(l.BaseQty), right: true);
                    Cell(table, n.Unit);
                    Cell(table, Layouts.Money(l.UnitCost, b.Language), right: true);
                    Cell(table, Layouts.Money(l.BaseQty * l.UnitCost, b.Language), right: true);
                }

                table.Cell().ColumnSpan(6).PaddingTop(3).AlignRight().Text(T("total")).Bold();
                table.Cell().PaddingTop(3).AlignRight().Text(Layouts.Money(lines.Sum(l => l.BaseQty * l.UnitCost), b.Language)).Bold();
            });
            Signatures(col, T("signature"), T("issuedBy"), T("receivedBy"));
        }));
    }

    public async Task<RenderedDocument?> AdjustmentAsync(Guid id, IReadOnlyCollection<Guid> allowed, CancellationToken ct = default)
    {
        var doc = await db.Set<StockAdjustment>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || !allowed.Contains(doc.WarehouseId))
        {
            return null;
        }

        var lines = await db.Set<StockAdjustmentLine>().AsNoTracking().Where(l => l.AdjustmentId == id).OrderBy(l => l.CreatedAtUtc).ToListAsync(ct).ConfigureAwait(false);
        var names = await NamesAsync(lines.Select(l => (l.ProductId, l.VariantId)), ct).ConfigureAwait(false);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        string T(string key) => DocText.Get(key, b.Language);
        var warehouse = await WarehouseNameAsync(doc.WarehouseId, ct).ConfigureAwait(false);

        return Layouts.A4(b, T("adjustment_" + (int)doc.Kind), doc.Number, doc.Date, c => c.Column(col =>
        {
            Voided(col, doc.VoidedAtUtc is not null, T);
            Facts(col, (T("warehouse"), warehouse), (T("reason"), doc.Reason), (T("witness"), doc.Witness));
            col.Item().PaddingTop(8).Table(table =>
            {
                table.ColumnsDefinition(cd =>
                {
                    cd.ConstantColumn(60);
                    cd.RelativeColumn(3);
                    cd.RelativeColumn(1.6f);
                    cd.ConstantColumn(55);
                    cd.ConstantColumn(30);
                    cd.ConstantColumn(70);
                });
                Header(table, T("code"), T("product"), $"{T("lot")} / {T("serials")}", (T("qty"), true), T("unit"), (T("value"), true));
                foreach (var l in lines)
                {
                    var n = names[(l.ProductId, l.VariantId)];
                    Cell(table, n.Code);
                    Cell(table, n.Name);
                    Cell(table, LotText(l.LotNo, null, l.Serials, T));
                    Cell(table, Qty(l.BaseQty), right: true);
                    Cell(table, n.Unit);
                    Cell(table, Layouts.Money(l.TotalCost, b.Language), right: true);
                }

                table.Cell().ColumnSpan(5).PaddingTop(3).AlignRight().Text(T("total")).Bold();
                table.Cell().PaddingTop(3).AlignRight().Text(Layouts.Money(lines.Sum(l => l.TotalCost), b.Language)).Bold();
            });
            Signatures(col, T("signature"), T("issuedBy"), T("authorizedBy"), T("witness"));
        }));
    }

    // ---- transfer note ------------------------------------------------------------------------

    public async Task<RenderedDocument?> TransferAsync(Guid id, IReadOnlyCollection<Guid> allowed, CancellationToken ct = default)
    {
        var entity = await db.Set<StockTransfer>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
        if (entity is null || !(allowed.Contains(entity.FromWarehouseId) || allowed.Contains(entity.ToWarehouseId)))
        {
            return null;
        }

        var t = await transfers.GetAsync(id, [], ct).ConfigureAwait(false);
        if (t is null)
        {
            return null;
        }

        var codes = await db.Set<Product>().AsNoTracking().Where(p => t.Lines.Select(l => l.ProductId).Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Code, ct).ConfigureAwait(false);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        string T(string key) => DocText.Get(key, b.Language);
        var s = t.Summary;
        var received = s.Status == 2;

        return Layouts.A4(b, T("transferNote"), s.Number, s.Date, c => c.Column(col =>
        {
            Facts(col, (T("from"), s.From), (T("to"), s.To), (T("status"), T("transfer_" + s.Status)), (T("note"), s.Note));
            col.Item().PaddingTop(8).Table(table =>
            {
                table.ColumnsDefinition(cd =>
                {
                    cd.ConstantColumn(60);
                    cd.RelativeColumn(3);
                    cd.RelativeColumn(1.6f);
                    cd.ConstantColumn(30);
                    cd.ConstantColumn(55);
                    cd.ConstantColumn(55);
                    cd.ConstantColumn(55);
                });
                Header(table, T("code"), T("product"), $"{T("lot")} / {T("serials")}", T("unit"), (T("sent"), true), (T("received"), true), (T("difference"), true));
                foreach (var l in t.Lines)
                {
                    Cell(table, codes.GetValueOrDefault(l.ProductId) ?? string.Empty);
                    Cell(table, l.Product);
                    Cell(table, LotText(l.LotNo, null, l.Serials.Count > 0 ? string.Join(", ", l.Serials) : null, T));
                    Cell(table, l.Unit);
                    Cell(table, Qty(l.SentQty), right: true);

                    // Before receipt the receiver writes on the paper; after, the system figures are printed.
                    Cell(table, received ? Qty(l.ReceivedQty ?? 0) : string.Empty, right: true);
                    Cell(table, received ? Qty((l.ReceivedQty ?? 0) - l.SentQty) : string.Empty, right: true);
                }
            });
            Signatures(col, T("signature"), T("dispatchedBy"), T("receivedBy"));
        }));
    }

    // ---- count sheet --------------------------------------------------------------------------

    /// <param name="blind">The sheet for counting: no system quantity, so counters don't copy it.</param>
    public async Task<RenderedDocument?> CountAsync(Guid id, bool blind, IReadOnlyCollection<Guid> allowed, CancellationToken ct = default)
    {
        var entity = await db.Set<StockCount>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (entity is null || !allowed.Contains(entity.WarehouseId))
        {
            return null;
        }

        var count = await counts.GetAsync(id, ct).ConfigureAwait(false);
        if (count is null)
        {
            return null;
        }

        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        string T(string key) => DocText.Get(key, b.Language);
        var s = count.Summary;
        var lines = count.Lines.OrderBy(l => l.Product, StringComparer.CurrentCulture).ThenBy(l => l.Variant, StringComparer.CurrentCulture).ThenBy(l => l.LotNo, StringComparer.Ordinal).ToList();

        return Layouts.A4(b, T(blind ? "countSheet" : "countResult"), s.Number, s.Date, c => c.Column(col =>
        {
            Facts(col, (T("warehouse"), s.Warehouse), (T("lines"), lines.Count.ToString(CultureInfo.InvariantCulture)), (T("note"), s.Note));
            col.Item().PaddingTop(8).Table(table =>
            {
                table.ColumnsDefinition(cd =>
                {
                    cd.ConstantColumn(60);
                    cd.RelativeColumn(3);
                    cd.RelativeColumn(1.4f);
                    cd.ConstantColumn(30);
                    if (!blind)
                    {
                        cd.ConstantColumn(55);
                    }

                    cd.ConstantColumn(65);
                    if (!blind)
                    {
                        cd.ConstantColumn(55);
                    }
                });
                if (blind)
                {
                    Header(table, T("code"), T("product"), $"{T("variant")} / {T("lot")}", T("unit"), (T("counted"), true));
                }
                else
                {
                    Header(table, T("code"), T("product"), $"{T("variant")} / {T("lot")}", T("unit"), (T("system"), true), (T("counted"), true), (T("difference"), true));
                }

                foreach (var l in lines)
                {
                    Cell(table, l.ProductCode, tall: blind);
                    Cell(table, l.Product, tall: blind);
                    Cell(table, string.Join(" · ", new[] { l.Variant, l.LotNo }.Where(x => !string.IsNullOrEmpty(x))), tall: blind);
                    Cell(table, l.Unit, tall: blind);
                    if (blind)
                    {
                        // A box to write the counted quantity in, as tall as the row.
                        table.Cell().BorderBottom(Border).BorderColor(Colors.Grey.Lighten2).PaddingVertical(2).PaddingLeft(4)
                            .Border(Border).BorderColor(Colors.Grey.Darken1).Height(16).Text(string.Empty);
                        continue;
                    }

                    Cell(table, Qty(l.SystemQty), right: true);
                    Cell(table, l.CountedQty is { } q ? Qty(q) : string.Empty, right: true);
                    Cell(table, l.CountedQty is { } c2 && c2 != l.SystemQty ? Qty(c2 - l.SystemQty) : string.Empty, right: true);
                }
            });
            Signatures(col, T("signature"), T("countedBy"), T("checkedBy"));
        }));
    }

    // ---- labels -------------------------------------------------------------------------------

    /// <summary>Product labels: name, variant, price and a Code 128 barcode (the product's barcode, else its code).</summary>
    public async Task<RenderedDocument?> LabelsAsync(IReadOnlyList<LabelLine> request, CancellationToken ct = default)
    {
        var wanted = request.Where(r => r.Copies > 0).ToList();
        if (wanted.Count == 0 || wanted.Sum(r => r.Copies) > MaxLabels)
        {
            return null;
        }

        var productIds = wanted.Select(r => r.ProductId).Distinct().ToList();
        var products = await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        var variants = await db.Set<Variant>().AsNoTracking().Where(v => productIds.Contains(v.ProductId)).ToDictionaryAsync(v => v.Id, ct).ConfigureAwait(false);
        var barcodes = await db.Set<Barcode>().AsNoTracking().Where(x => productIds.Contains(x.ProductId) && x.QtyPerUnit == 1).ToListAsync(ct).ConfigureAwait(false);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);

        var labels = new List<Action<IContainer>>();
        foreach (var r in wanted)
        {
            if (!products.TryGetValue(r.ProductId, out var p))
            {
                return null;
            }

            var v = r.VariantId is { } vid ? variants.GetValueOrDefault(vid) : null;
            var code = barcodes.FirstOrDefault(x => x.ProductId == p.Id && x.VariantId == v?.Id)?.Value
                ?? (v is null ? barcodes.FirstOrDefault(x => x.ProductId == p.Id && x.VariantId is null)?.Value : null)
                ?? v?.Code ?? p.Code;
            var price = v?.SalePrice ?? p.SalePrice;
            var label = Layouts.ProductLabel(p.Name, v?.Label, Layouts.Money(price, b.Language) + " " + b.Currency, code);
            for (var i = 0; i < r.Copies; i++)
            {
                labels.Add(label);
            }
        }

        return Layouts.Labels(labels);
    }

    /// <summary>A print run is capped so a typo (10 000 instead of 100) doesn't waste a roll.</summary>
    public const int MaxLabels = 500;

    // ---- helpers ------------------------------------------------------------------------------

    private sealed record ItemName(string Code, string Name, string Unit);

    /// <summary>Code, name (with variant) and stock unit per product / variant.</summary>
    private async Task<Dictionary<(Guid, Guid), ItemName>> NamesAsync(IEnumerable<(Guid ProductId, Guid VariantId)> keys, CancellationToken ct)
    {
        var list = keys.Distinct().ToList();
        var productIds = list.Select(k => k.ProductId).Distinct().ToList();
        var variantIds = list.Select(k => k.VariantId).Where(v => v != Guid.Empty).Distinct().ToList();
        var products = await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        var variants = await db.Set<Variant>().AsNoTracking().Where(v => variantIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct).ConfigureAwait(false);
        var units = await db.Set<Unit>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Symbol, ct).ConfigureAwait(false);
        return list.ToDictionary(k => k, k =>
        {
            var p = products.GetValueOrDefault(k.ProductId);
            var v = variants.GetValueOrDefault(k.VariantId);
            return new ItemName(v?.Code ?? p?.Code ?? "?", v is null ? p?.Name ?? "?" : $"{p?.Name} · {v.Label}", p is null ? "?" : units.GetValueOrDefault(p.BaseUnitId) ?? "?");
        });
    }

    private async Task<string> WarehouseNameAsync(Guid id, CancellationToken ct) =>
        await db.Set<Warehouse>().AsNoTracking().Where(w => w.Id == id).Select(w => w.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? "?";

    private static string Qty(decimal q) => q.ToString("0.###", CultureInfo.InvariantCulture);

    private static string LotText(string? lot, DateOnly? expiry, string? serials, Func<string, string> t)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(lot))
        {
            parts.Add(expiry is { } e ? $"{lot} ({t("expiry")} {e:dd/MM/yyyy})" : lot);
        }

        if (!string.IsNullOrWhiteSpace(serials))
        {
            parts.Add(serials.Replace("\n", ", ", StringComparison.Ordinal));
        }

        return string.Join(" · ", parts);
    }

    private static void Voided(ColumnDescriptor col, bool voided, Func<string, string> t)
    {
        if (voided)
        {
            col.Item().PaddingBottom(6).Text(t("voided")).FontSize(16).Bold().FontColor(Colors.Red.Medium);
        }
    }

    /// <summary>Label: value pairs under the title band (empty values are left out).</summary>
    private static void Facts(ColumnDescriptor col, params (string Label, string? Value)[] facts)
    {
        foreach (var (label, value) in facts.Where(f => !string.IsNullOrWhiteSpace(f.Value)))
        {
            col.Item().Text(text =>
            {
                text.Span(label + ": ").FontColor(Colors.Grey.Darken1);
                text.Span(value!).SemiBold();
            });
        }
    }

    private static void Header(TableDescriptor table, params object[] columns) => table.Header(h =>
    {
        foreach (var c in columns)
        {
            var (text, right) = c is ValueTuple<string, bool> t ? t : ((string)c, false);
            var cell = h.Cell().BorderBottom(1).BorderColor(Colors.Grey.Darken1).PaddingVertical(3).PaddingHorizontal(2);
            (right ? cell.AlignRight() : cell).Text(text).Bold().FontSize(8.5f);
        }
    });

    /// <param name="tall">Count sheets: rows tall enough to write in.</param>
    private static void Cell(TableDescriptor table, string text, bool right = false, bool tall = false)
    {
        var cell = table.Cell().BorderBottom(Border).BorderColor(Colors.Grey.Lighten2).PaddingVertical(tall ? 6 : 2.5f).PaddingHorizontal(2);
        (right ? cell.AlignRight() : cell).Text(text);
    }

    /// <summary>Signature boxes at the end of a document.</summary>
    private static void Signatures(ColumnDescriptor col, string caption, params string[] roles) => col.Item().PaddingTop(30).Row(row =>
    {
        foreach (var role in roles)
        {
            row.RelativeItem().PaddingHorizontal(8).Column(c =>
            {
                c.Item().Text(role).Bold();
                c.Item().PaddingTop(28).LineHorizontal(Border);
                c.Item().Text(caption).FontSize(7).FontColor(Colors.Grey.Darken1);
            });
        }
    });
}
