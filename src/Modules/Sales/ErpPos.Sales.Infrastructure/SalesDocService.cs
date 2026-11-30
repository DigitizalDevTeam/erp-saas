using ErpPos.Inventory.Contracts;
using ErpPos.Platform.Data;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Domain;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Infrastructure;

/// <summary>
/// Sales documents (PHASE-03 part 3): one model for quotation, proforma, proposal, invoice, delivery
/// note and credit note; draft → issued → closed / voided; per-line conversions with open quantities.
/// Stock leaves with the delivery note, or with an invoice that delivers now; a credit note can bring
/// goods back. The customer account is the same ledger the POS uses. Receipts go through Treasury.
/// Journals come from the Accounting posting hook (invoice / credit note issue and void, receipts, stock).
/// </summary>
public sealed class SalesDocService(ErpPosDbContext db, IStockGateway stock, ITreasuryGateway treasury, IDocumentNumbering numbering, ITaxDirectory taxes,
    CustomerService customers, IClock clock, ICurrentActor actor)
{
    public const string DocumentSource = "sal_doc";
    public const string ReceiptSource = "sal_receipt";
    public const string ReceiptSeries = "receipt";

    private DateOnly Today => DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

    public static string SeriesFor(SalesDocType type) => type switch
    {
        SalesDocType.Quotation => "quotation",
        SalesDocType.Proforma => "proforma",
        SalesDocType.Proposal => "proposal",
        SalesDocType.Invoice => "invoice",
        SalesDocType.DeliveryNote => "delivery_note",
        _ => "credit_note",
    };

    private static bool CanConvert(SalesDocType from, SalesDocType to) => (from, to) switch
    {
        (SalesDocType.Quotation, SalesDocType.Proforma or SalesDocType.Proposal or SalesDocType.Invoice or SalesDocType.DeliveryNote) => true,
        (SalesDocType.Proposal, SalesDocType.Proforma or SalesDocType.Invoice) => true,
        (SalesDocType.Proforma, SalesDocType.Invoice) => true,
        (SalesDocType.Invoice, SalesDocType.DeliveryNote or SalesDocType.CreditNote) => true,
        (SalesDocType.DeliveryNote, SalesDocType.Invoice) => true,
        _ => false,
    };

    // ---- drafts ------------------------------------------------------------------------------

    public async Task<SalesDocResult> SaveDraftAsync(Guid? id, SaveSalesDocumentRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (!Enum.IsDefined(typeof(SalesDocType), r.Type))
        {
            return SalesDocResult.Fail("sales.type", "Unknown document type.");
        }

        if (r.Lines is null || r.Lines.Count == 0 || r.Lines.Any(l => l.Qty <= 0 || l.UnitPrice < 0 || l.Discount < 0 || (l.ProductId is null && string.IsNullOrWhiteSpace(l.Description))))
        {
            return SalesDocResult.Fail("sales.lines", "Add lines with a product or a description, a quantity above zero and a price.");
        }

        var customer = await db.Set<Customer>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == r.CustomerId && c.IsActive, ct).ConfigureAwait(false);
        if (customer is null)
        {
            return SalesDocResult.Fail("sales.customer", "Choose an active customer.");
        }

        var type = (SalesDocType)r.Type;
        var movesStock = type == SalesDocType.DeliveryNote || (r.MovesStock && type is SalesDocType.Invoice or SalesDocType.CreditNote);
        if (movesStock && r.WarehouseId is null)
        {
            return SalesDocResult.Fail("sales.warehouse", "Choose the warehouse the goods leave from (or come back to).");
        }

        var doc = id is { } existing ? await db.Set<SalesDocument>().FirstOrDefaultAsync(d => d.Id == existing, ct).ConfigureAwait(false) : null;
        if (id is not null && (doc is null || doc.Status != SalesDocStatus.Draft || doc.Type != type))
        {
            return SalesDocResult.Fail("sales.not_draft", "Only a draft can be changed.");
        }

        var rates = (await taxes.ListActiveAsync(ct).ConfigureAwait(false)).ToDictionary(t => t.Id);
        if (doc is null)
        {
            doc = new SalesDocument(type, customer.Id, r.Date);
            db.Add(doc);
        }
        else
        {
            db.RemoveRange(await db.Set<SalesDocTax>().Where(t => t.DocumentId == doc.Id).ToListAsync(ct).ConfigureAwait(false));
            db.RemoveRange(await db.Set<SalesDocLine>().Where(l => l.DocumentId == doc.Id).ToListAsync(ct).ConfigureAwait(false));
        }

        (doc.CustomerId, doc.Date, doc.DueDate, doc.WarehouseId, doc.CustomerReference, doc.Note, doc.MovesStock, doc.SourceDocumentId) =
            (customer.Id, r.Date, r.DueDate, r.WarehouseId, Clean(r.CustomerReference, 60), Clean(r.Note, 500), movesStock, r.SourceDocumentId ?? doc.SourceDocumentId);

        var no = 0;
        var (net, tax) = (0m, 0m);
        foreach (var l in r.Lines)
        {
            var pricing = l.ProductId is { } pid ? await stock.PricingAsync(pid, l.VariantId, null, r.WarehouseId ?? Guid.Empty, ct).ConfigureAwait(false) : null;
            if (l.ProductId is not null && pricing is null)
            {
                return SalesDocResult.Fail("sales.product", "A product on the document doesn't exist.");
            }

            var codes = l.TaxCodeIds is { } given ? given : pricing?.TaxCodeIds ?? [];
            var lineRates = new List<SaleMath.TaxRate>();
            foreach (var code in codes.Distinct())
            {
                if (!rates.TryGetValue(code, out var t))
                {
                    return SalesDocResult.Fail("sales.tax", "A tax on the document is not active.");
                }

                lineRates.Add(new SaleMath.TaxRate(t.Id, t.Code, t.RatePercent));
            }

            var price = l.UnitPrice ?? pricing?.UnitPrice ?? 0;
            var inclusive = l.PriceIncludesTax ?? pricing?.PriceIncludesTax ?? false;
            var amounts = SaleMath.Line(l.Qty, price, l.Discount, inclusive, lineRates);
            var line = new SalesDocLine(doc.Id, ++no, Clean(l.Description, 200) ?? pricing!.Name, l.Qty, price)
            {
                ProductId = l.ProductId,
                VariantId = l.VariantId,
                UnitId = l.UnitId ?? pricing?.UnitId,
                PriceIncludesTax = inclusive,
                Discount = amounts.Discount,
                NetAmount = amounts.Net,
                TaxAmount = amounts.Tax,
                Total = amounts.Total,
                IsStock = pricing?.TrackStock ?? false,
                SourceLineId = l.SourceLineId,
            };
            db.Add(line);
            foreach (var t in amounts.Taxes)
            {
                db.Add(new SalesDocTax(doc.Id, line.Id, t.TaxCodeId, t.Code, t.RatePercent, t.BaseAmount, t.TaxAmount));
            }

            (net, tax) = (net + line.NetAmount, tax + line.TaxAmount);
        }

        (doc.NetTotal, doc.TaxTotal, doc.Total) = (net, tax, net + tax);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SalesDocResult.Ok(doc.Id);
    }

    // ---- issue -------------------------------------------------------------------------------

    /// <summary>
    /// Issues a draft: number; credit limit for an invoice; stock out (delivery note, or invoice that
    /// delivers now, for lines not already delivered) or back (credit note that returns goods); the
    /// customer account; the source document closes when fully used.
    /// </summary>
    public Task<SalesDocResult> IssueAsync(Guid id, CancellationToken ct = default) => RunAsync(async () =>
    {
        var doc = await db.Set<SalesDocument>().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || doc.Status != SalesDocStatus.Draft)
        {
            return SalesDocResult.Fail("sales.not_draft", "Only a draft can be issued.");
        }

        var customer = await db.Set<Customer>().AsNoTracking().FirstAsync(c => c.Id == doc.CustomerId, ct).ConfigureAwait(false);
        var lines = await db.Set<SalesDocLine>().Where(l => l.DocumentId == id).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);
        foreach (var l in lines.Where(l => l.SourceLineId is not null))
        {
            if (await OpenQtyAsync(l.SourceLineId!.Value, doc.Type, ct).ConfigureAwait(false) is { } open && l.Qty > open)
            {
                return SalesDocResult.Fail("sales.over", $"Line {l.LineNo} is more than is still open on the source document ({open:0.###}).");
            }
        }

        if (doc.Type == SalesDocType.Invoice && customer.CreditLimit > 0
            && (await customers.BalanceAsync(customer.Id, ct).ConfigureAwait(false))!.Outstanding + doc.Total > customer.CreditLimit)
        {
            return SalesDocResult.Fail("sales.credit_limit", $"The customer's credit limit ({customer.CreditLimit:N2}) would be exceeded.");
        }

        doc.Number = await numbering.NextAsync(SeriesFor(doc.Type), doc.Date, null, ct).ConfigureAwait(false);
        (doc.Status, doc.IssuedAtUtc, doc.IssuedBy) = (SalesDocStatus.Open, clock.UtcNow.UtcDateTime, actor.UserId);

        if (doc.MovesStock && doc.Type is SalesDocType.Invoice or SalesDocType.DeliveryNote)
        {
            // Lines that came from a delivery note already left the warehouse.
            var delivered = await DeliveredSourceLinesAsync(lines, ct).ConfigureAwait(false);
            var outLines = lines.Where(l => l.IsStock && l.ProductId is not null && !delivered.Contains(l.Id))
                .Select(l => new SaleStockLine(l.Id, doc.WarehouseId!.Value, new SaleLineRequest(l.ProductId!.Value, l.VariantId, l.Qty))).ToList();
            if (outLines.Count > 0)
            {
                var issued = await stock.IssueAsync(new SaleStockRequest(DocumentSource, doc.Id, doc.Date, false, outLines), ct).ConfigureAwait(false);
                if (!issued.Success)
                {
                    return SalesDocResult.Fail(issued.ErrorCode ?? "stock.failed", issued.ErrorMessage ?? "The goods could not be taken from stock.");
                }

                foreach (var l in lines)
                {
                    l.CostAmount = issued.CostByLine.GetValueOrDefault(l.Id);
                }
            }
        }
        else if (doc.MovesStock && doc.Type == SalesDocType.CreditNote)
        {
            var back = await ReturnGoodsAsync(doc, lines, ct).ConfigureAwait(false);
            if (back is not null)
            {
                return back;
            }
        }

        if (doc.ReceivableSign != 0)
        {
            doc.DueDate ??= doc.Type == SalesDocType.Invoice ? doc.Date.AddDays(customer.CreditDays) : null;
            db.Add(new CustomerEntry(customer.Id, doc.Date, doc.DueDate, DocumentSource, doc.Id, doc.Number,
                doc.ReceivableSign > 0 ? doc.Total : 0, doc.ReceivableSign < 0 ? doc.Total : 0));
        }

        if (doc.Type == SalesDocType.CreditNote || (doc.Type == SalesDocType.Invoice && doc.Total == 0))
        {
            doc.Status = SalesDocStatus.Closed;
        }

        if (doc.SourceDocumentId is { } source)
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await RefreshStatusAsync(source, ct).ConfigureAwait(false);
        }

        return SalesDocResult.Ok(doc.Id, doc.Number);
    }, ct);

    /// <summary>Lines whose source line is a delivery note line (the stock left with that delivery note).</summary>
    private async Task<HashSet<Guid>> DeliveredSourceLinesAsync(List<SalesDocLine> lines, CancellationToken ct)
    {
        var sources = lines.Where(l => l.SourceLineId is not null).Select(l => l.SourceLineId!.Value).ToList();
        var delivered = await (from l in db.Set<SalesDocLine>().AsNoTracking()
                               join d in db.Set<SalesDocument>().AsNoTracking() on l.DocumentId equals d.Id
                               where sources.Contains(l.Id) && (d.Type == SalesDocType.DeliveryNote || (d.Type == SalesDocType.Invoice && d.MovesStock))
                               select l.Id).ToListAsync(ct).ConfigureAwait(false);
        return lines.Where(l => l.SourceLineId is { } s && delivered.Contains(s)).Select(l => l.Id).ToHashSet();
    }

    /// <summary>A credit note that returns goods: each line comes back against the document its goods left with.</summary>
    private async Task<SalesDocResult?> ReturnGoodsAsync(SalesDocument credit, List<SalesDocLine> lines, CancellationToken ct)
    {
        var groups = new Dictionary<Guid, List<ReturnStockLine>>();
        foreach (var l in lines.Where(l => l.IsStock && l.SourceLineId is not null))
        {
            // The invoice line, or the delivery note line it came from, is the one that moved stock.
            var carrier = await db.Set<SalesDocLine>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == l.SourceLineId, ct).ConfigureAwait(false);
            if (carrier is null)
            {
                continue;
            }

            var carrierDoc = await db.Set<SalesDocument>().AsNoTracking().FirstAsync(d => d.Id == carrier.DocumentId, ct).ConfigureAwait(false);
            if (!carrierDoc.MovesStock && carrier.SourceLineId is { } up)
            {
                carrier = await db.Set<SalesDocLine>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == up, ct).ConfigureAwait(false);
                carrierDoc = carrier is null ? null! : await db.Set<SalesDocument>().AsNoTracking().FirstAsync(d => d.Id == carrier.DocumentId, ct).ConfigureAwait(false);
            }

            if (carrier is null || carrierDoc is null || !carrierDoc.MovesStock || carrier.Qty == 0)
            {
                continue;
            }

            if (!groups.TryGetValue(carrierDoc.Id, out var list))
            {
                groups[carrierDoc.Id] = list = [];
            }

            list.Add(new ReturnStockLine(carrier.Id, l.Id, l.Qty / carrier.Qty));
        }

        foreach (var (original, list) in groups)
        {
            var r = await stock.ReturnAsync(DocumentSource, original, DocumentSource, credit.Id, credit.Date, list, ct).ConfigureAwait(false);
            if (!r.Success)
            {
                return SalesDocResult.Fail(r.ErrorCode ?? "stock.failed", r.ErrorMessage ?? "The goods could not be taken back into stock.");
            }
        }

        return null;
    }

    // ---- convert / open quantities / status ----------------------------------------------------

    public async Task<SalesDocResult> ConvertAsync(Guid id, ConvertSalesRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var doc = await db.Set<SalesDocument>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || doc.Status is SalesDocStatus.Draft or SalesDocStatus.Voided)
        {
            return SalesDocResult.Fail("sales.not_open", "Only an issued document can be taken further.");
        }

        if (!Enum.IsDefined(typeof(SalesDocType), r.ToType) || !CanConvert(doc.Type, (SalesDocType)r.ToType))
        {
            return SalesDocResult.Fail("sales.convert", "This document can't be converted to that type.");
        }

        var to = (SalesDocType)r.ToType;
        if (to == SalesDocType.DeliveryNote && doc.Type == SalesDocType.Invoice && doc.MovesStock)
        {
            return SalesDocResult.Fail("sales.delivered", "The goods of this invoice already left with it.");
        }

        var lines = await db.Set<SalesDocLine>().AsNoTracking().Where(l => l.DocumentId == id).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);
        var lineTaxes = (await db.Set<SalesDocTax>().AsNoTracking().Where(t => t.DocumentId == id).ToListAsync(ct).ConfigureAwait(false)).ToLookup(t => t.LineId, t => t.TaxCodeId);
        var requests = new List<SalesLineRequest>();
        foreach (var l in lines)
        {
            var qty = await OpenQtyAsync(l.Id, to, ct).ConfigureAwait(false) ?? l.Qty;
            if (qty <= 0)
            {
                continue;
            }

            requests.Add(new SalesLineRequest(l.ProductId, l.VariantId, l.Description, qty, l.UnitId, l.UnitPrice, l.PriceIncludesTax,
                l.Qty == 0 ? 0 : SaleMath.Round(l.Discount * qty / l.Qty), lineTaxes[l.Id].ToList(), l.Id));
        }

        if (requests.Count == 0)
        {
            return SalesDocResult.Fail("sales.nothing_open", "Everything on this document was already taken further.");
        }

        // An invoice from a delivery note doesn't move stock again; one from an offer delivers now; a credit note returns goods when it was delivered.
        var moves = to switch
        {
            SalesDocType.Invoice => doc.Type != SalesDocType.DeliveryNote,
            SalesDocType.CreditNote => doc.MovesStock || await db.Set<SalesDocLine>().AnyAsync(l => l.DocumentId == id && l.SourceLineId != null, ct).ConfigureAwait(false),
            _ => false,
        };
        return await SaveDraftAsync(null, new SaveSalesDocumentRequest(r.ToType, doc.CustomerId, Today, null, doc.WarehouseId, doc.CustomerReference, null,
            moves && doc.WarehouseId is not null, requests, doc.Id), ct).ConfigureAwait(false);
    }

    /// <summary>What's still open on a source line for the next type; null when that pair isn't tracked (offers).</summary>
    private async Task<decimal?> OpenQtyAsync(Guid sourceLineId, SalesDocType next, CancellationToken ct)
    {
        var source = await db.Set<SalesDocLine>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == sourceLineId, ct).ConfigureAwait(false);
        if (source is null)
        {
            return null;
        }

        var sourceType = await db.Set<SalesDocument>().AsNoTracking().Where(d => d.Id == source.DocumentId).Select(d => d.Type).FirstAsync(ct).ConfigureAwait(false);
        if (sourceType is SalesDocType.Quotation or SalesDocType.Proforma or SalesDocType.Proposal)
        {
            return null;
        }

        var used = await (from l in db.Set<SalesDocLine>().AsNoTracking()
                          join d in db.Set<SalesDocument>().AsNoTracking() on l.DocumentId equals d.Id
                          where l.SourceLineId == sourceLineId && d.Type == next && (d.Status == SalesDocStatus.Open || d.Status == SalesDocStatus.Closed)
                          select l.Qty).SumAsync(ct).ConfigureAwait(false);
        return source.Qty - used;
    }

    private async Task RefreshStatusAsync(Guid id, CancellationToken ct)
    {
        var doc = await db.Set<SalesDocument>().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || doc.Status is SalesDocStatus.Draft or SalesDocStatus.Voided)
        {
            return;
        }

        bool done;
        if (doc.Type is SalesDocType.Quotation or SalesDocType.Proforma or SalesDocType.Proposal)
        {
            done = await db.Set<SalesDocument>().AnyAsync(d => d.SourceDocumentId == id && (d.Status == SalesDocStatus.Open || d.Status == SalesDocStatus.Closed), ct)
                .ConfigureAwait(false);
        }
        else if (doc.Type == SalesDocType.Invoice)
        {
            done = await OutstandingAsync(doc, ct).ConfigureAwait(false) <= 0;
        }
        else
        {
            // A delivery note closes when everything on it is invoiced.
            var lines = await db.Set<SalesDocLine>().AsNoTracking().Where(l => l.DocumentId == id).Select(l => l.Id).ToListAsync(ct).ConfigureAwait(false);
            done = true;
            foreach (var l in lines)
            {
                if (await OpenQtyAsync(l, SalesDocType.Invoice, ct).ConfigureAwait(false) is > 0)
                {
                    done = false;
                    break;
                }
            }
        }

        doc.Status = done ? SalesDocStatus.Closed : SalesDocStatus.Open;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    // ---- void --------------------------------------------------------------------------------

    public Task<SalesDocResult> VoidAsync(Guid id, VoidSalesRequest r, CancellationToken ct = default) => RunAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(r);
        var doc = await db.Set<SalesDocument>().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || doc.Status == SalesDocStatus.Voided)
        {
            return SalesDocResult.Fail("sales.not_found", "Document not found or already voided.");
        }

        if (doc.Status == SalesDocStatus.Draft)
        {
            db.RemoveRange(await db.Set<SalesDocTax>().Where(t => t.DocumentId == id).ToListAsync(ct).ConfigureAwait(false));
            db.RemoveRange(await db.Set<SalesDocLine>().Where(l => l.DocumentId == id).ToListAsync(ct).ConfigureAwait(false));
            db.Remove(doc);
            return SalesDocResult.Ok(id);
        }

        if (string.IsNullOrWhiteSpace(r.Reason))
        {
            return SalesDocResult.Fail("sales.reason", "Enter why the document is voided.");
        }

        if (await db.Set<SalesDocument>().AnyAsync(d => d.SourceDocumentId == id && (d.Status == SalesDocStatus.Open || d.Status == SalesDocStatus.Closed), ct)
                .ConfigureAwait(false))
        {
            return SalesDocResult.Fail("sales.used", "A later document was made from this one; void that first.");
        }

        if (doc.Type == SalesDocType.Invoice && await PaidAsync(id, ct).ConfigureAwait(false) > 0)
        {
            return SalesDocResult.Fail("sales.paid", "Receipts are allocated to this invoice; void them first.");
        }

        if (await stock.ReverseAsync(DocumentSource, id, Today, ct).ConfigureAwait(false) is { Success: false } back)
        {
            return SalesDocResult.Fail(back.ErrorCode ?? "stock.failed", back.ErrorMessage ?? "The stock could not be reversed.");
        }

        if (doc.ReceivableSign != 0)
        {
            db.Add(new CustomerEntry(doc.CustomerId, Today, null, DocumentSource, doc.Id, doc.Number, doc.ReceivableSign < 0 ? doc.Total : 0, doc.ReceivableSign > 0 ? doc.Total : 0));
        }

        (doc.Status, doc.VoidedAtUtc, doc.VoidReason) = (SalesDocStatus.Voided, clock.UtcNow.UtcDateTime, Clean(r.Reason, 300));
        if (doc.SourceDocumentId is { } source)
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await RefreshStatusAsync(source, ct).ConfigureAwait(false);
        }

        return SalesDocResult.Ok(doc.Id, doc.Number);
    }, ct);

    // ---- reads -------------------------------------------------------------------------------

    public async Task<IReadOnlyList<SalesDocSummaryDto>> ListAsync(int? type, int? status, Guid? customerId, DateOnly from, DateOnly to, string? q, CancellationToken ct = default)
    {
        var query = db.Set<SalesDocument>().AsNoTracking().Where(d => d.Date >= from && d.Date <= to && (type == null || (int)d.Type == type)
            && (status == null || (int)d.Status == status) && (customerId == null || d.CustomerId == customerId));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var t = q.Trim();
            query = query.Where(d => d.Number.Contains(t) || (d.CustomerReference != null && d.CustomerReference.Contains(t)));
        }

        var docs = await query.OrderByDescending(d => d.Date).ThenByDescending(d => d.CreatedAtUtc).Take(500).ToListAsync(ct).ConfigureAwait(false);
        return await SummariesAsync(docs, ct).ConfigureAwait(false);
    }

    public async Task<SalesDocDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var doc = await db.Set<SalesDocument>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null)
        {
            return null;
        }

        var lines = await db.Set<SalesDocLine>().AsNoTracking().Where(l => l.DocumentId == id).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);
        var lineTaxes = (await db.Set<SalesDocTax>().AsNoTracking().Where(t => t.DocumentId == id).ToListAsync(ct).ConfigureAwait(false)).ToLookup(t => t.LineId, t => t.TaxCodeId);
        SalesDocType? next = doc.Type switch
        {
            SalesDocType.Invoice when !doc.MovesStock => SalesDocType.DeliveryNote,
            SalesDocType.DeliveryNote => SalesDocType.Invoice,
            _ => null,
        };
        var dtos = new List<SalesLineDto>();
        foreach (var l in lines)
        {
            var open = next is { } n && doc.Status is SalesDocStatus.Open or SalesDocStatus.Closed ? await OpenQtyAsync(l.Id, n, ct).ConfigureAwait(false) ?? 0 : 0;
            dtos.Add(new SalesLineDto(l.Id, l.LineNo, l.ProductId, l.VariantId, l.Description, l.Qty, l.UnitId, l.UnitPrice, l.PriceIncludesTax, l.Discount, l.NetAmount,
                l.TaxAmount, l.Total, l.IsStock, lineTaxes[l.Id].ToList(), l.SourceLineId, open));
        }

        return new SalesDocDto((await SummariesAsync([doc], ct).ConfigureAwait(false))[0], doc.WarehouseId, doc.MovesStock, doc.Note, doc.NetTotal, doc.TaxTotal,
            doc.VoidReason, dtos);
    }

    private async Task<IReadOnlyList<SalesDocSummaryDto>> SummariesAsync(IReadOnlyList<SalesDocument> docs, CancellationToken ct)
    {
        var ids = docs.Select(d => d.CustomerId).Distinct().ToList();
        var names = await db.Set<Customer>().AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct).ConfigureAwait(false);
        var paid = await PaidByDocumentAsync(docs.Where(d => d.Type == SalesDocType.Invoice).Select(d => d.Id).ToList(), ct).ConfigureAwait(false);
        var credited = await CreditedByInvoiceAsync(docs.Where(d => d.Type == SalesDocType.Invoice).Select(d => d.Id).ToList(), ct).ConfigureAwait(false);
        return docs.Select(d =>
        {
            var p = paid.GetValueOrDefault(d.Id) + credited.GetValueOrDefault(d.Id);
            var outstanding = d.Type == SalesDocType.Invoice && d.Status is SalesDocStatus.Open or SalesDocStatus.Closed ? Math.Max(0, d.Total - p) : 0;
            return new SalesDocSummaryDto(d.Id, (int)d.Type, d.Number, (int)d.Status, d.CustomerId, names.GetValueOrDefault(d.CustomerId) ?? "?", d.Date, d.DueDate,
                d.CustomerReference, d.Total, p, outstanding, d.SourceDocumentId);
        }).ToList();
    }

    // ---- receipts ----------------------------------------------------------------------------

    private async Task<Dictionary<Guid, decimal>> PaidByDocumentAsync(List<Guid> ids, CancellationToken ct) =>
        ids.Count == 0
            ? []
            : await (from a in db.Set<ReceiptAllocation>().AsNoTracking()
                     join r in db.Set<CustomerReceipt>().AsNoTracking() on a.ReceiptId equals r.Id
                     where ids.Contains(a.DocumentId) && r.VoidedAtUtc == null
                     group a by a.DocumentId into g
                     select new { g.Key, Sum = g.Sum(x => x.Amount) }).ToDictionaryAsync(x => x.Key, x => x.Sum, ct).ConfigureAwait(false);

    /// <summary>Issued credit notes made from an invoice reduce what is still owed on it.</summary>
    private async Task<Dictionary<Guid, decimal>> CreditedByInvoiceAsync(List<Guid> ids, CancellationToken ct) =>
        ids.Count == 0
            ? []
            : await db.Set<SalesDocument>().AsNoTracking()
                .Where(d => d.Type == SalesDocType.CreditNote && d.SourceDocumentId != null && ids.Contains(d.SourceDocumentId.Value)
                            && (d.Status == SalesDocStatus.Open || d.Status == SalesDocStatus.Closed))
                .GroupBy(d => d.SourceDocumentId!.Value).Select(g => new { g.Key, Sum = g.Sum(d => d.Total) }).ToDictionaryAsync(x => x.Key, x => x.Sum, ct).ConfigureAwait(false);

    private async Task<decimal> PaidAsync(Guid id, CancellationToken ct) => (await PaidByDocumentAsync([id], ct).ConfigureAwait(false)).GetValueOrDefault(id);

    private async Task<decimal> OutstandingAsync(SalesDocument invoice, CancellationToken ct) =>
        invoice.Total - await PaidAsync(invoice.Id, ct).ConfigureAwait(false) - (await CreditedByInvoiceAsync([invoice.Id], ct).ConfigureAwait(false)).GetValueOrDefault(invoice.Id);

    /// <summary>Money from a customer into a treasury account, allocated to invoices (given, or oldest first); extra stays as credit.</summary>
    public Task<SalesDocResult> ReceiveAsync(CreateCustomerReceiptRequest r, CancellationToken ct = default) => RunAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Amount <= 0)
        {
            return SalesDocResult.Fail("receipt.amount", "Enter an amount above zero.");
        }

        var customer = await db.Set<Customer>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == r.CustomerId, ct).ConfigureAwait(false);
        if (customer is null)
        {
            return SalesDocResult.Fail("receipt.customer", "Choose the customer.");
        }

        var invoices = await db.Set<SalesDocument>().Where(d => d.CustomerId == customer.Id && d.Type == SalesDocType.Invoice && d.Status == SalesDocStatus.Open)
            .OrderBy(d => d.DueDate ?? d.Date).ThenBy(d => d.Date).ToListAsync(ct).ConfigureAwait(false);
        var owed = new Dictionary<Guid, decimal>();
        foreach (var inv in invoices)
        {
            owed[inv.Id] = await OutstandingAsync(inv, ct).ConfigureAwait(false);
        }

        var allocations = new List<(SalesDocument Invoice, decimal Amount)>();
        if (r.Allocations is { Count: > 0 } given)
        {
            foreach (var a in given)
            {
                var inv = invoices.FirstOrDefault(i => i.Id == a.DocumentId);
                if (inv is null || a.Amount <= 0 || a.Amount > owed[inv.Id])
                {
                    return SalesDocResult.Fail("receipt.allocation", "Each allocation must be an open invoice of this customer, up to what is still owed on it.");
                }

                allocations.Add((inv, SaleMath.Round(a.Amount)));
            }

            if (allocations.Sum(a => a.Amount) > r.Amount)
            {
                return SalesDocResult.Fail("receipt.over_allocated", "The allocations are more than the receipt.");
            }
        }
        else
        {
            var left = r.Amount;
            foreach (var inv in invoices.Where(i => owed[i.Id] > 0))
            {
                if (left <= 0)
                {
                    break;
                }

                var take = Math.Min(left, owed[inv.Id]);
                allocations.Add((inv, take));
                left -= take;
            }
        }

        var date = r.Date ?? Today;
        var number = await numbering.NextAsync(ReceiptSeries, date, null, ct).ConfigureAwait(false);
        var receipt = new CustomerReceipt(number, customer.Id, date, r.MoneyAccountId, SaleMath.Round(r.Amount)) { Reference = Clean(r.Reference, 100), Note = Clean(r.Note, 500) };
        db.Add(receipt);
        foreach (var (inv, amount) in allocations)
        {
            db.Add(new ReceiptAllocation(receipt.Id, inv.Id, amount));
        }

        db.Add(new CustomerEntry(customer.Id, date, null, ReceiptSource, receipt.Id, number, 0, receipt.Amount));
        treasury.Post(new MoneyPost(ReceiptSource, receipt.Id, date, null, number,
            [new MoneyLine(r.MoneyAccountId, true, (int)MoneyKindCode.CustomerReceipt, receipt.Amount, null, receipt.Reference ?? customer.Name)]));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        foreach (var inv in allocations.Select(a => a.Invoice).Distinct())
        {
            await RefreshStatusAsync(inv.Id, ct).ConfigureAwait(false);
        }

        return SalesDocResult.Ok(receipt.Id, number);
    }, ct);

    public Task<SalesDocResult> VoidReceiptAsync(Guid id, CancellationToken ct = default) => RunAsync(async () =>
    {
        var receipt = await db.Set<CustomerReceipt>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (receipt is null || receipt.VoidedAtUtc is not null)
        {
            return SalesDocResult.Fail("receipt.not_found", "Receipt not found or already voided.");
        }

        receipt.VoidedAtUtc = clock.UtcNow.UtcDateTime;
        db.Add(new CustomerEntry(receipt.CustomerId, Today, null, ReceiptSource, receipt.Id, receipt.Number, receipt.Amount, 0));
        treasury.Post(new MoneyPost(ReceiptSource, receipt.Id, Today, null, receipt.Number,
            [new MoneyLine(receipt.MoneyAccountId, false, (int)MoneyKindCode.CustomerReceipt, receipt.Amount, null, receipt.Reference)]));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        foreach (var inv in await db.Set<ReceiptAllocation>().AsNoTracking().Where(a => a.ReceiptId == id).Select(a => a.DocumentId).Distinct().ToListAsync(ct).ConfigureAwait(false))
        {
            await RefreshStatusAsync(inv, ct).ConfigureAwait(false);
        }

        return SalesDocResult.Ok(receipt.Id, receipt.Number);
    }, ct);

    public async Task<IReadOnlyList<CustomerReceiptDto>> ReceiptsAsync(Guid? customerId, CancellationToken ct = default)
    {
        var receipts = await db.Set<CustomerReceipt>().AsNoTracking().Where(x => customerId == null || x.CustomerId == customerId).OrderByDescending(x => x.Date)
            .ThenByDescending(x => x.CreatedAtUtc).Take(500).ToListAsync(ct).ConfigureAwait(false);
        var ids = receipts.Select(x => x.Id).ToList();
        var allocations = (await db.Set<ReceiptAllocation>().AsNoTracking().Where(a => ids.Contains(a.ReceiptId)).ToListAsync(ct).ConfigureAwait(false)).ToLookup(a => a.ReceiptId);
        var customerIds = receipts.Select(x => x.CustomerId).Distinct().ToList();
        var names = await db.Set<Customer>().AsNoTracking().Where(c => customerIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct).ConfigureAwait(false);
        return receipts.Select(x => new CustomerReceiptDto(x.Id, x.Number, x.CustomerId, names.GetValueOrDefault(x.CustomerId) ?? "?", x.Date, x.MoneyAccountId, x.Amount,
            x.Reference, x.VoidedAtUtc is not null, allocations[x.Id].Select(a => new ReceiptAllocationRequest(a.DocumentId, a.Amount)).ToList())).ToList();
    }

    public async Task<CustomerStatementDto?> StatementAsync(Guid customerId, CancellationToken ct = default)
    {
        var customer = await db.Set<Customer>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId, ct).ConfigureAwait(false);
        if (customer is null)
        {
            return null;
        }

        var entries = await db.Set<CustomerEntry>().AsNoTracking().Where(e => e.CustomerId == customerId).OrderBy(e => e.Date).ThenBy(e => e.CreatedAtUtc).ToListAsync(ct)
            .ConfigureAwait(false);
        var running = 0m;
        var rows = entries.Select(e =>
        {
            running += e.Debit - e.Credit;
            return new CustomerStatementRowDto(e.Date, e.Number, e.SourceType, e.Debit, e.Credit, running, e.DueDate);
        }).ToList();
        var balance = await customers.BalanceAsync(customerId, ct).ConfigureAwait(false);
        return new CustomerStatementDto(customer.Id, customer.Name, customer.TaxNumber, running, balance?.Overdue ?? 0, rows);
    }

    // ---- helpers -----------------------------------------------------------------------------

    private static string? Clean(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= max ? s.Trim() : s.Trim()[..max];

    private async Task<SalesDocResult> RunAsync(Func<Task<SalesDocResult>> work, CancellationToken ct)
    {
        var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false) : null;
        try
        {
            var result = await work().ConfigureAwait(false);
            if (!result.Success)
            {
                db.ChangeTracker.Clear();
                if (tx is not null)
                {
                    await tx.RollbackAsync(ct).ConfigureAwait(false);
                }

                return result;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            if (tx is not null)
            {
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }

            return result;
        }
        catch
        {
            db.ChangeTracker.Clear();
            if (tx is not null)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
            }

            throw;
        }
        finally
        {
            if (tx is not null)
            {
                await tx.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
