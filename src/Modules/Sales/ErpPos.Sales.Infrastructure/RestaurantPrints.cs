using System.Globalization;
using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using ErpPos.Sales.Domain;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;

namespace ErpPos.Sales.Infrastructure;

/// <summary>80 mm restaurant prints: #93 kitchen / bar ticket of one send, #24 pre-payment bill (consulta de mesa).</summary>
public sealed class RestaurantPrints(ErpPosDbContext db, IDocumentBrandingSource branding)
{
    /// <param name="zone">1 kitchen, 2 bar.</param>
    public async Task<RenderedDocument?> TicketAsync(Guid orderId, int round, int zone, string? waiter, CancellationToken ct = default)
    {
        var order = await db.Set<TableOrder>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct).ConfigureAwait(false);
        if (order is null)
        {
            return null;
        }

        var lines = await db.Set<TableOrderLine>().AsNoTracking().Where(l => l.OrderId == orderId && l.Round == round && l.Zone == zone && l.Status != OrderLineStatus.Cancelled)
            .OrderBy(l => l.SentAtUtc).ToListAsync(ct).ConfigureAwait(false);
        var table = await TableAsync(order, ct).ConfigureAwait(false);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        string T(string key) => DocText.Get(key, b.Language);
        return Layouts.Roll80(b, T(zone == 2 ? "barTicket" : "kitchenTicket"), $"{T("order")} {order.Number}", lines.FirstOrDefault()?.SentAtUtc.ToLocalTime() ?? DateTime.Now,
            c => c.Column(col =>
            {
                col.Item().Text(table ?? T("orderType_" + (int)order.Type)).FontSize(16).Bold();
                col.Item().Text($"{T("round")} {round}   ·   {T("waiter")}: {waiter ?? "—"}" + (order.Guests > 0 ? $"   ·   {T("guests")}: {order.Guests}" : string.Empty)).FontSize(8);
                col.Item().PaddingVertical(3).LineHorizontal(0.5f);
                foreach (var l in lines)
                {
                    col.Item().PaddingTop(2).Text($"{l.Qty.ToString("0.###", CultureInfo.InvariantCulture)} x  {l.Description}").FontSize(12).SemiBold();
                    if (l.Note is { } note)
                    {
                        col.Item().PaddingLeft(14).Text($"» {note}").FontSize(11).Bold();
                    }
                }
            }));
    }

    /// <summary>Void ticket (#93): tells the kitchen / bar to stop a line it already received.</summary>
    public async Task<RenderedDocument?> VoidTicketAsync(Guid lineId, string? waiter, CancellationToken ct = default)
    {
        var line = await db.Set<TableOrderLine>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == lineId && l.Status == OrderLineStatus.Cancelled, ct).ConfigureAwait(false);
        var order = line is null ? null : await db.Set<TableOrder>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == line.OrderId, ct).ConfigureAwait(false);
        if (line is null || order is null)
        {
            return null;
        }

        var table = await TableAsync(order, ct).ConfigureAwait(false);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        string T(string key) => DocText.Get(key, b.Language);
        return Layouts.Roll80(b, $"*** {T("voidTicket")} ***", $"{T("order")} {order.Number}", (line.VoidedAtUtc ?? DateTime.UtcNow).ToLocalTime(), c => c.Column(col =>
        {
            col.Item().Text(table ?? T("orderType_" + (int)order.Type)).FontSize(16).Bold();
            col.Item().Text($"{T("round")} {line.Round}   ·   {T("waiter")}: {waiter ?? "—"}").FontSize(8);
            col.Item().PaddingVertical(3).LineHorizontal(0.5f);
            col.Item().Text($"{line.Qty.ToString("0.###", CultureInfo.InvariantCulture)} x  {line.Description}").FontSize(13).Bold().Strikethrough();
            if (line.VoidReason is { } reason)
            {
                col.Item().PaddingTop(4).Text($"{T("voidReason")}: {reason}").FontSize(10);
            }
        }));
    }

    public async Task<RenderedDocument?> BillAsync(Guid orderId, string? waiter, CancellationToken ct = default)
    {
        var order = await db.Set<TableOrder>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct).ConfigureAwait(false);
        if (order is null)
        {
            return null;
        }

        var lines = (await db.Set<TableOrderLine>().AsNoTracking().Where(l => l.OrderId == orderId && l.Status != OrderLineStatus.Cancelled).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(l => (l.Description, l.UnitPrice)).Select(g => (g.Key.Description, g.Key.UnitPrice, Qty: g.Sum(l => l.Qty), Total: g.Sum(RestaurantService.LineTotal))).ToList();
        var table = await TableAsync(order, ct).ConfigureAwait(false);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        string T(string key) => DocText.Get(key, b.Language);
        string M(decimal v) => Layouts.Money(v, b.Language);
        return Layouts.Roll80(b, T("preBill"), $"{T("order")} {order.Number}", DateTime.Now, c => c.Column(col =>
        {
            col.Item().Text(table ?? order.CustomerName ?? T("orderType_" + (int)order.Type)).FontSize(12).Bold();
            col.Item().Text($"{T("waiter")}: {waiter ?? "—"}" + (order.Guests > 0 ? $"   ·   {T("guests")}: {order.Guests}" : string.Empty)).FontSize(8);
            col.Item().PaddingVertical(3).LineHorizontal(0.5f);
            foreach (var l in lines)
            {
                col.Item().Text(l.Description);
                col.Item().Row(r =>
                {
                    r.RelativeItem().Text($"  {l.Qty.ToString("0.###", CultureInfo.InvariantCulture)} x {M(l.UnitPrice)}").FontSize(8);
                    r.AutoItem().Text(M(l.Total)).FontSize(8.5f);
                });
            }

            col.Item().PaddingVertical(4).LineHorizontal(0.5f);
            col.Item().Row(r =>
            {
                r.RelativeItem().Text(T("total")).FontSize(12).Bold();
                r.AutoItem().Text($"{M(lines.Sum(l => l.Total))} {b.Currency}").FontSize(12).Bold();
            });
            if (order.Guests > 1)
            {
                col.Item().Text($"{T("perGuest")}: {M(Math.Round(lines.Sum(l => l.Total) / order.Guests, 2))}").FontSize(8);
            }

            col.Item().PaddingTop(6).AlignCenter().Text(T("notInvoice")).FontSize(8).Bold();
            col.Item().AlignCenter().Text(T("computerProcessed")).FontSize(7).FontColor(Colors.Grey.Darken1);
        }));
    }

    private async Task<string?> TableAsync(TableOrder order, CancellationToken ct) =>
        order.TableId is { } t
            ? await db.Set<DiningTable>().AsNoTracking().Where(x => x.Id == t).Select(x => x.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false)
            : null;
}
