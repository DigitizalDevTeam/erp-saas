using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.Purchases.Contracts;
using ErpPos.Purchases.Domain;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Purchases.Infrastructure;

/// <summary>
/// Purchases core (PHASE-03 part 1). One document model for every purchase type, a draft → issued →
/// closed / voided life cycle, conversions as links (order → goods received → bill), goods received
/// as the only purchase stock-in, the supplier account, and payments through Treasury. Journals come
/// from the Accounting posting hook when a bill / note is issued or voided and when money moves.
/// </summary>
public sealed class PurchaseService(ErpPosDbContext db, IStockGateway stock, ITreasuryGateway treasury, IDocumentNumbering numbering, ITaxDirectory taxes,
    IClock clock, ICurrentActor actor)
{
    public const string DocumentSource = "pur_doc";
    public const string PaymentSource = "pur_payment";
    public const string PaymentSeries = "supplier_payment";

    private DateOnly Today => DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

    public static string SeriesFor(PurchaseDocType type) => type switch
    {
        PurchaseDocType.Quotation => "purchase_quotation",
        PurchaseDocType.Proforma => "purchase_proforma",
        PurchaseDocType.Order => "purchase_order",
        PurchaseDocType.GoodsReceived => "goods_received",
        PurchaseDocType.Bill => "bill",
        PurchaseDocType.BillCredit => "bill_credit_note",
        _ => "bill_debit_note",
    };

    /// <summary>Which conversions are allowed (the document life cycle, D14).</summary>
    private static bool CanConvert(PurchaseDocType from, PurchaseDocType to) => (from, to) switch
    {
        (PurchaseDocType.Quotation, PurchaseDocType.Proforma or PurchaseDocType.Order or PurchaseDocType.Bill) => true,
        (PurchaseDocType.Proforma, PurchaseDocType.Order or PurchaseDocType.Bill) => true,
        (PurchaseDocType.Order, PurchaseDocType.GoodsReceived or PurchaseDocType.Bill) => true,
        (PurchaseDocType.GoodsReceived, PurchaseDocType.Bill) => true,
        (PurchaseDocType.Bill, PurchaseDocType.BillCredit or PurchaseDocType.DebitNote) => true,
        _ => false,
    };

    // ---- vendors -----------------------------------------------------------------------------

    public async Task<IReadOnlyList<VendorDto>> VendorsAsync(string? q, bool includeInactive, CancellationToken ct = default)
    {
        var query = db.Set<Vendor>().AsNoTracking().Where(v => !v.IsDeleted && (includeInactive || v.IsActive));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var t = q.Trim();
            query = query.Where(v => v.Name.Contains(t) || v.Code.Contains(t) || (v.TaxNumber != null && v.TaxNumber.Contains(t)));
        }

        var vendors = await query.OrderBy(v => v.Name).Take(500).ToListAsync(ct).ConfigureAwait(false);
        var ids = vendors.Select(v => v.Id).ToList();
        var entries = await db.Set<VendorEntry>().AsNoTracking().Where(e => ids.Contains(e.VendorId)).ToListAsync(ct).ConfigureAwait(false);
        return vendors.Select(v => VendorDto(v, entries.Where(e => e.VendorId == v.Id).ToList())).ToList();
    }

    private VendorDto VendorDto(Vendor v, IReadOnlyList<VendorEntry> entries)
    {
        var balance = entries.Sum(e => e.Credit - e.Debit);
        var paid = entries.Sum(e => e.Debit);
        var overdue = Math.Max(0, entries.Where(e => e.Credit > 0 && e.DueDate is { } d && d < Today).Sum(e => e.Credit) - paid);
        return new VendorDto(v.Id, v.Code, v.Name, v.TaxNumber, v.Phone, v.Email, v.Address, v.PaymentDays, v.IsActive, v.Note, balance, Math.Min(overdue, Math.Max(balance, 0)));
    }

    public async Task<PurchaseResult> SaveVendorAsync(Guid? id, SaveVendorRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Name) || r.PaymentDays < 0)
        {
            return PurchaseResult.Fail("vendor.invalid", "Enter the supplier's name.");
        }

        var vendor = id is { } existing ? await db.Set<Vendor>().FirstOrDefaultAsync(v => v.Id == existing, ct).ConfigureAwait(false) : null;
        if (id is not null && vendor is null)
        {
            return PurchaseResult.Fail("vendor.not_found", "Supplier not found.");
        }

        var code = string.IsNullOrWhiteSpace(r.Code) ? null : r.Code.Trim().ToUpperInvariant();
        if (code is not null && await db.Set<Vendor>().AnyAsync(v => v.Code == code && v.Id != id, ct).ConfigureAwait(false))
        {
            return PurchaseResult.Fail("vendor.code", "Another supplier has this code.");
        }

        if (vendor is null)
        {
            vendor = new Vendor(code ?? await numbering.NextAsync("vendor", Today, null, ct).ConfigureAwait(false), r.Name.Trim());
            db.Add(vendor);
        }
        else if (code is not null)
        {
            vendor.Code = code;
        }

        (vendor.Name, vendor.TaxNumber, vendor.Phone, vendor.Email, vendor.Address, vendor.PaymentDays, vendor.IsActive, vendor.Note) =
            (r.Name.Trim(), Clean(r.TaxNumber, 30), Clean(r.Phone, 40), Clean(r.Email, 120), Clean(r.Address, 300), r.PaymentDays, r.IsActive, Clean(r.Note, 500));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return PurchaseResult.Ok(vendor.Id, vendor.Code);
    }

    public async Task<VendorStatementDto?> StatementAsync(Guid vendorId, CancellationToken ct = default)
    {
        var vendor = await db.Set<Vendor>().AsNoTracking().FirstOrDefaultAsync(v => v.Id == vendorId, ct).ConfigureAwait(false);
        if (vendor is null)
        {
            return null;
        }

        var entries = await db.Set<VendorEntry>().AsNoTracking().Where(e => e.VendorId == vendorId).OrderBy(e => e.Date).ThenBy(e => e.CreatedAtUtc)
            .ToListAsync(ct).ConfigureAwait(false);
        var running = 0m;
        var rows = entries.Select(e =>
        {
            running += e.Credit - e.Debit;
            return new VendorStatementRowDto(e.Date, e.Number, e.SourceType, e.Debit, e.Credit, running, e.DueDate);
        }).ToList();
        return new VendorStatementDto(VendorDto(vendor, entries), rows);
    }

    // ---- documents ---------------------------------------------------------------------------

    /// <summary>Creates or replaces a draft (lines and amounts recalculated). Issued documents can't change.</summary>
    public async Task<PurchaseResult> SaveDraftAsync(Guid? id, SavePurchaseDocumentRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (!Enum.IsDefined(typeof(PurchaseDocType), r.Type))
        {
            return PurchaseResult.Fail("purchase.type", "Unknown document type.");
        }

        if (r.Lines is null || r.Lines.Count == 0 || r.Lines.Any(l => l.Qty <= 0 || l.UnitCost < 0 || l.Discount < 0 || (l.ProductId is null && string.IsNullOrWhiteSpace(l.Description))))
        {
            return PurchaseResult.Fail("purchase.lines", "Add lines with a product or a description, a quantity above zero and a cost.");
        }

        var vendor = await db.Set<Vendor>().AsNoTracking().FirstOrDefaultAsync(v => v.Id == r.VendorId && v.IsActive, ct).ConfigureAwait(false);
        if (vendor is null)
        {
            return PurchaseResult.Fail("purchase.vendor", "Choose an active supplier.");
        }

        var type = (PurchaseDocType)r.Type;
        if (type == PurchaseDocType.GoodsReceived && r.WarehouseId is null)
        {
            return PurchaseResult.Fail("purchase.warehouse", "Choose the warehouse the goods go into.");
        }

        var doc = id is { } existing ? await db.Set<PurchaseDocument>().FirstOrDefaultAsync(d => d.Id == existing, ct).ConfigureAwait(false) : null;
        if (id is not null && (doc is null || doc.Status != PurchaseDocStatus.Draft || doc.Type != type))
        {
            return PurchaseResult.Fail("purchase.not_draft", "Only a draft can be changed.");
        }

        var productIds = r.Lines.Where(l => l.ProductId is not null).Select(l => l.ProductId!.Value).Distinct().ToList();
        var products = await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        if (productIds.Any(p => !products.ContainsKey(p)))
        {
            return PurchaseResult.Fail("purchase.product", "A product on the document doesn't exist.");
        }

        var productTaxes = (await db.Set<ProductTax>().AsNoTracking().Where(t => productIds.Contains(t.ProductId)).ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(t => t.ProductId, t => t.TaxCodeId);
        var rates = (await taxes.ListActiveAsync(ct).ConfigureAwait(false)).ToDictionary(t => t.Id);

        if (doc is null)
        {
            doc = new PurchaseDocument(type, vendor.Id, r.Date);
            db.Add(doc);
        }
        else
        {
            db.RemoveRange(await db.Set<PurchaseTax>().Where(t => t.DocumentId == doc.Id).ToListAsync(ct).ConfigureAwait(false));
            db.RemoveRange(await db.Set<PurchaseLine>().Where(l => l.DocumentId == doc.Id).ToListAsync(ct).ConfigureAwait(false));
        }

        (doc.VendorId, doc.Date, doc.DueDate, doc.WarehouseId, doc.SupplierReference, doc.Note, doc.SourceDocumentId) =
            (vendor.Id, r.Date, r.DueDate, r.WarehouseId, Clean(r.SupplierReference, 60), Clean(r.Note, 500), r.SourceDocumentId ?? doc.SourceDocumentId);

        var no = 0;
        var (net, tax) = (0m, 0m);
        foreach (var l in r.Lines)
        {
            var product = l.ProductId is { } pid ? products[pid] : null;
            var line = new PurchaseLine(doc.Id, ++no, Clean(l.Description, 200) ?? product!.Name, l.Qty, l.UnitCost)
            {
                ProductId = product?.Id,
                VariantId = l.VariantId,
                UnitId = l.UnitId ?? product?.BaseUnitId,
                Discount = R(l.Discount),
                IsStock = product?.TrackStock ?? false,
                SourceLineId = l.SourceLineId,
                LotNo = Clean(l.LotNo, 40)?.ToUpperInvariant(),
                ExpiryDate = l.ExpiryDate,
                Serials = l.Serials is { Count: > 0 } s ? string.Join('\n', s.Select(x => x.Trim()).Where(x => x.Length > 0)) : null,
            };
            line.NetAmount = R((l.Qty * l.UnitCost) - line.Discount);
            if (line.NetAmount < 0)
            {
                return PurchaseResult.Fail("purchase.discount", "A discount can't be more than the line.");
            }

            var codes = l.TaxCodeIds is { Count: > 0 } given ? given : product is null ? [] : productTaxes[product.Id].ToList();
            foreach (var code in codes.Distinct())
            {
                if (!rates.TryGetValue(code, out var rate))
                {
                    return PurchaseResult.Fail("purchase.tax", "A tax on the document is not active.");
                }

                var amount = R(line.NetAmount * rate.RatePercent / 100);
                db.Add(new PurchaseTax(doc.Id, line.Id, rate.Id, rate.Code, rate.RatePercent, line.NetAmount, amount));
                line.TaxAmount += amount;
            }

            line.Total = line.NetAmount + line.TaxAmount;
            (net, tax) = (net + line.NetAmount, tax + line.TaxAmount);
            db.Add(line);
        }

        (doc.NetTotal, doc.TaxTotal, doc.Total) = (net, tax, net + tax);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return PurchaseResult.Ok(doc.Id);
    }

    /// <summary>
    /// Issues a draft: number from its series; goods received takes the stock in; a bill / note goes on
    /// the supplier account (the posting hook writes the journal); the source document closes when
    /// everything it had was taken further.
    /// </summary>
    public Task<PurchaseResult> IssueAsync(Guid id, CancellationToken ct = default) => RunAsync(async () =>
    {
        var doc = await db.Set<PurchaseDocument>().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || doc.Status != PurchaseDocStatus.Draft)
        {
            return PurchaseResult.Fail("purchase.not_draft", "Only a draft can be issued.");
        }

        var vendor = await db.Set<Vendor>().AsNoTracking().FirstAsync(v => v.Id == doc.VendorId, ct).ConfigureAwait(false);
        var lines = await db.Set<PurchaseLine>().Where(l => l.DocumentId == id).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);

        // Over-receiving / over-billing a source line is refused.
        foreach (var l in lines.Where(l => l.SourceLineId is not null))
        {
            var open = await OpenQtyAsync(l.SourceLineId!.Value, doc.Type, ct).ConfigureAwait(false);
            if (open is { } o && l.Qty > o)
            {
                return PurchaseResult.Fail("purchase.over", $"Line {l.LineNo} is more than is still open on the source document ({o:0.###}).");
            }
        }

        doc.Number = await numbering.NextAsync(SeriesFor(doc.Type), doc.Date, null, ct).ConfigureAwait(false);
        (doc.Status, doc.IssuedAtUtc, doc.IssuedBy) = (PurchaseDocStatus.Open, clock.UtcNow.UtcDateTime, actor.UserId);

        if (doc.Type == PurchaseDocType.GoodsReceived)
        {
            var stockLines = lines.Where(l => l.IsStock && l.ProductId is not null && l.UnitId is not null).Select(l =>
                new ReceiveStockLine(l.Id, l.ProductId!.Value, l.VariantId, l.Qty, l.UnitId!.Value, l.Qty == 0 ? 0 : l.NetAmount / l.Qty, l.LotNo, l.ExpiryDate,
                    l.Serials?.Split('\n', StringSplitOptions.RemoveEmptyEntries))).ToList();
            if (stockLines.Count > 0)
            {
                var received = await stock.ReceiveAsync(new ReceiveStockRequest(DocumentSource, doc.Id, doc.WarehouseId!.Value, doc.Date, stockLines, doc.Number), ct)
                    .ConfigureAwait(false);
                if (!received.Success)
                {
                    return PurchaseResult.Fail(received.ErrorCode ?? "stock.failed", received.ErrorMessage ?? "The goods could not be taken into stock.");
                }
            }
        }

        if (doc.PayableSign != 0)
        {
            doc.DueDate ??= doc.Type == PurchaseDocType.BillCredit ? null : doc.Date.AddDays(vendor.PaymentDays);
            db.Add(new VendorEntry(vendor.Id, doc.Date, doc.DueDate, DocumentSource, doc.Id, doc.Number,
                doc.PayableSign < 0 ? doc.Total : 0, doc.PayableSign > 0 ? doc.Total : 0));
        }

        // Documents with nothing left to take further close; the source closes when fully used.
        if (doc.Type is PurchaseDocType.BillCredit or PurchaseDocType.DebitNote)
        {
            doc.Status = PurchaseDocStatus.Closed;
        }

        if (doc.SourceDocumentId is { } source)
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await RefreshStatusAsync(source, ct).ConfigureAwait(false);
        }

        return PurchaseResult.Ok(doc.Id, doc.Number);
    }, ct);

    /// <summary>A new draft of <see cref="ConvertDocumentRequest.ToType"/> with what's still open on this document (links kept per line).</summary>
    public async Task<PurchaseResult> ConvertAsync(Guid id, ConvertDocumentRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var doc = await db.Set<PurchaseDocument>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || doc.Status is PurchaseDocStatus.Draft or PurchaseDocStatus.Voided)
        {
            return PurchaseResult.Fail("purchase.not_open", "Only an issued document can be taken further.");
        }

        if (!Enum.IsDefined(typeof(PurchaseDocType), r.ToType) || !CanConvert(doc.Type, (PurchaseDocType)r.ToType))
        {
            return PurchaseResult.Fail("purchase.convert", "This document can't be converted to that type.");
        }

        var to = (PurchaseDocType)r.ToType;
        var lines = await db.Set<PurchaseLine>().AsNoTracking().Where(l => l.DocumentId == id).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);
        var lineTaxes = (await db.Set<PurchaseTax>().AsNoTracking().Where(t => t.DocumentId == id).ToListAsync(ct).ConfigureAwait(false)).ToLookup(t => t.LineId, t => t.TaxCodeId);
        var requests = new List<PurchaseLineRequest>();
        foreach (var l in lines)
        {
            var qty = await OpenQtyAsync(l.Id, to, ct).ConfigureAwait(false) ?? l.Qty;
            if (qty <= 0)
            {
                continue;
            }

            var discount = l.Qty == 0 ? 0 : R(l.Discount * qty / l.Qty);
            requests.Add(new PurchaseLineRequest(l.ProductId, l.VariantId, l.Description, qty, l.UnitId, l.UnitCost, discount, lineTaxes[l.Id].ToList(), l.LotNo,
                l.ExpiryDate, l.Serials?.Split('\n', StringSplitOptions.RemoveEmptyEntries), l.Id));
        }

        if (requests.Count == 0)
        {
            return PurchaseResult.Fail("purchase.nothing_open", "Everything on this document was already taken further.");
        }

        var warehouse = doc.WarehouseId ?? (to == PurchaseDocType.GoodsReceived
            ? await db.Set<Warehouse>().AsNoTracking().Where(w => w.IsActive && !w.IsDeleted).OrderBy(w => w.Sort).Select(w => (Guid?)w.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false)
            : null);
        return await SaveDraftAsync(null, new SavePurchaseDocumentRequest(r.ToType, doc.VendorId, Today, null, warehouse,
            to is PurchaseDocType.BillCredit or PurchaseDocType.DebitNote ? doc.Number : doc.SupplierReference, null, requests, doc.Id), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// How much of a source line is still open for the next document type: an order line not yet
    /// received (or billed directly), a received line not yet billed. Null when the type doesn't track it.
    /// </summary>
    private async Task<decimal?> OpenQtyAsync(Guid sourceLineId, PurchaseDocType next, CancellationToken ct)
    {
        var source = await db.Set<PurchaseLine>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == sourceLineId, ct).ConfigureAwait(false);
        if (source is null)
        {
            return null;
        }

        var sourceType = await db.Set<PurchaseDocument>().AsNoTracking().Where(d => d.Id == source.DocumentId).Select(d => d.Type).FirstAsync(ct).ConfigureAwait(false);
        if (sourceType is PurchaseDocType.Quotation or PurchaseDocType.Proforma || next is PurchaseDocType.BillCredit or PurchaseDocType.DebitNote)
        {
            return null; // offers and notes don't track quantities
        }

        var used = await (from l in db.Set<PurchaseLine>().AsNoTracking()
                          join d in db.Set<PurchaseDocument>().AsNoTracking() on l.DocumentId equals d.Id
                          where l.SourceLineId == sourceLineId && (d.Status == PurchaseDocStatus.Open || d.Status == PurchaseDocStatus.Closed)
                          select l.Qty).SumAsync(ct).ConfigureAwait(false);
        return source.Qty - used;
    }

    /// <summary>Closes a document when nothing is open on it any more (or reopens it after a void downstream).</summary>
    private async Task RefreshStatusAsync(Guid id, CancellationToken ct)
    {
        var doc = await db.Set<PurchaseDocument>().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || doc.Status is PurchaseDocStatus.Draft or PurchaseDocStatus.Voided)
        {
            return;
        }

        bool done;
        if (doc.Type is PurchaseDocType.Quotation or PurchaseDocType.Proforma)
        {
            done = await db.Set<PurchaseDocument>().AnyAsync(d => d.SourceDocumentId == id && (d.Status == PurchaseDocStatus.Open || d.Status == PurchaseDocStatus.Closed), ct)
                .ConfigureAwait(false);
        }
        else if (doc.Type == PurchaseDocType.Bill)
        {
            done = await OutstandingAsync(doc, ct).ConfigureAwait(false) <= 0;
        }
        else
        {
            var lines = await db.Set<PurchaseLine>().AsNoTracking().Where(l => l.DocumentId == id).Select(l => l.Id).ToListAsync(ct).ConfigureAwait(false);
            done = true;
            foreach (var l in lines)
            {
                if (await OpenQtyAsync(l, doc.Type == PurchaseDocType.Order ? PurchaseDocType.GoodsReceived : PurchaseDocType.Bill, ct).ConfigureAwait(false) is > 0)
                {
                    done = false;
                    break;
                }
            }
        }

        doc.Status = done ? PurchaseDocStatus.Closed : PurchaseDocStatus.Open;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Voids a document: a draft is deleted; goods received takes the stock back out (only before it
    /// was billed); a bill / note comes off the supplier account (only while nothing is paid on it).
    /// </summary>
    public Task<PurchaseResult> VoidAsync(Guid id, VoidPurchaseRequest r, CancellationToken ct = default) => RunAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(r);
        var doc = await db.Set<PurchaseDocument>().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || doc.Status == PurchaseDocStatus.Voided)
        {
            return PurchaseResult.Fail("purchase.not_found", "Document not found or already voided.");
        }

        if (doc.Status == PurchaseDocStatus.Draft)
        {
            db.RemoveRange(await db.Set<PurchaseTax>().Where(t => t.DocumentId == id).ToListAsync(ct).ConfigureAwait(false));
            db.RemoveRange(await db.Set<PurchaseLine>().Where(l => l.DocumentId == id).ToListAsync(ct).ConfigureAwait(false));
            db.Remove(doc);
            return PurchaseResult.Ok(id);
        }

        if (string.IsNullOrWhiteSpace(r.Reason))
        {
            return PurchaseResult.Fail("purchase.reason", "Enter why the document is voided.");
        }

        if (await db.Set<PurchaseDocument>().AnyAsync(d => d.SourceDocumentId == id && (d.Status == PurchaseDocStatus.Open || d.Status == PurchaseDocStatus.Closed), ct)
                .ConfigureAwait(false))
        {
            return PurchaseResult.Fail("purchase.used", "A later document was made from this one; void that first.");
        }

        if (doc.Type == PurchaseDocType.Bill && await PaidAsync(id, ct).ConfigureAwait(false) > 0)
        {
            return PurchaseResult.Fail("purchase.paid", "Payments are allocated to this bill; void them first.");
        }

        if (doc.Type == PurchaseDocType.GoodsReceived && await stock.ReverseAsync(DocumentSource, id, Today, ct).ConfigureAwait(false) is { Success: false } back)
        {
            return PurchaseResult.Fail(back.ErrorCode ?? "stock.failed", back.ErrorMessage ?? "The goods could not be taken back out of stock.");
        }

        if (doc.PayableSign != 0)
        {
            db.Add(new VendorEntry(doc.VendorId, Today, null, DocumentSource, doc.Id, doc.Number, doc.PayableSign > 0 ? doc.Total : 0, doc.PayableSign < 0 ? doc.Total : 0));
        }

        (doc.Status, doc.VoidedAtUtc, doc.VoidReason) = (PurchaseDocStatus.Voided, clock.UtcNow.UtcDateTime, Clean(r.Reason, 300));
        if (doc.SourceDocumentId is { } source)
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await RefreshStatusAsync(source, ct).ConfigureAwait(false);
        }

        return PurchaseResult.Ok(doc.Id, doc.Number);
    }, ct);

    public async Task<IReadOnlyList<PurchaseDocSummaryDto>> ListAsync(int? type, int? status, Guid? vendorId, DateOnly from, DateOnly to, string? q,
        CancellationToken ct = default)
    {
        var query = db.Set<PurchaseDocument>().AsNoTracking().Where(d => d.Date >= from && d.Date <= to && (type == null || (int)d.Type == type)
            && (status == null || (int)d.Status == status) && (vendorId == null || d.VendorId == vendorId));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var t = q.Trim();
            query = query.Where(d => d.Number.Contains(t) || (d.SupplierReference != null && d.SupplierReference.Contains(t)));
        }

        var docs = await query.OrderByDescending(d => d.Date).ThenByDescending(d => d.CreatedAtUtc).Take(500).ToListAsync(ct).ConfigureAwait(false);
        return await SummariesAsync(docs, ct).ConfigureAwait(false);
    }

    public async Task<PurchaseDocDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var doc = await db.Set<PurchaseDocument>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null)
        {
            return null;
        }

        var lines = await db.Set<PurchaseLine>().AsNoTracking().Where(l => l.DocumentId == id).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);
        var lineTaxes = (await db.Set<PurchaseTax>().AsNoTracking().Where(t => t.DocumentId == id).ToListAsync(ct).ConfigureAwait(false)).ToLookup(t => t.LineId, t => t.TaxCodeId);
        var next = doc.Type switch
        {
            PurchaseDocType.Order => PurchaseDocType.GoodsReceived,
            PurchaseDocType.GoodsReceived => PurchaseDocType.Bill,
            _ => (PurchaseDocType?)null,
        };
        var dtos = new List<PurchaseLineDto>();
        foreach (var l in lines)
        {
            var open = next is { } n && doc.Status is PurchaseDocStatus.Open or PurchaseDocStatus.Closed ? await OpenQtyAsync(l.Id, n, ct).ConfigureAwait(false) ?? 0 : 0;
            dtos.Add(new PurchaseLineDto(l.Id, l.LineNo, l.ProductId, l.VariantId, l.Description, l.Qty, l.UnitId, l.UnitCost, l.Discount, l.NetAmount, l.TaxAmount,
                l.Total, l.IsStock, lineTaxes[l.Id].ToList(), l.LotNo, l.ExpiryDate, l.Serials?.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? [],
                l.SourceLineId, open));
        }

        var summary = (await SummariesAsync([doc], ct).ConfigureAwait(false))[0];
        return new PurchaseDocDto(summary, doc.WarehouseId, doc.Note, doc.NetTotal, doc.TaxTotal, doc.VoidReason, dtos);
    }

    private async Task<IReadOnlyList<PurchaseDocSummaryDto>> SummariesAsync(IReadOnlyList<PurchaseDocument> docs, CancellationToken ct)
    {
        var vendorIds = docs.Select(d => d.VendorId).Distinct().ToList();
        var names = await db.Set<Vendor>().AsNoTracking().Where(v => vendorIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Name, ct).ConfigureAwait(false);
        var billIds = docs.Where(d => d.Type == PurchaseDocType.Bill).Select(d => d.Id).ToList();
        var paid = await PaidByDocumentAsync(billIds, ct).ConfigureAwait(false);
        return docs.Select(d =>
        {
            var p = paid.GetValueOrDefault(d.Id);
            var outstanding = d.Type == PurchaseDocType.Bill && d.Status is PurchaseDocStatus.Open or PurchaseDocStatus.Closed ? d.Total - p : 0;
            return new PurchaseDocSummaryDto(d.Id, (int)d.Type, d.Number, (int)d.Status, d.VendorId, names.GetValueOrDefault(d.VendorId) ?? "?", d.Date, d.DueDate,
                d.SupplierReference, d.Total, p, outstanding, d.SourceDocumentId);
        }).ToList();
    }

    // ---- payments ----------------------------------------------------------------------------

    private async Task<Dictionary<Guid, decimal>> PaidByDocumentAsync(List<Guid> documentIds, CancellationToken ct) =>
        documentIds.Count == 0
            ? []
            : await (from a in db.Set<PaymentAllocation>().AsNoTracking()
                     join p in db.Set<SupplierPayment>().AsNoTracking() on a.PaymentId equals p.Id
                     where documentIds.Contains(a.DocumentId) && p.VoidedAtUtc == null
                     group a by a.DocumentId into g
                     select new { g.Key, Sum = g.Sum(x => x.Amount) }).ToDictionaryAsync(x => x.Key, x => x.Sum, ct).ConfigureAwait(false);

    private async Task<decimal> PaidAsync(Guid documentId, CancellationToken ct) =>
        (await PaidByDocumentAsync([documentId], ct).ConfigureAwait(false)).GetValueOrDefault(documentId);

    private async Task<decimal> OutstandingAsync(PurchaseDocument bill, CancellationToken ct) => bill.Total - await PaidAsync(bill.Id, ct).ConfigureAwait(false);

    /// <summary>
    /// Pays a supplier from a treasury account: the money leaves through the one money path, the
    /// supplier account is debited, and the amount is allocated to bills (given, or oldest first).
    /// What isn't allocated stays as an advance on the supplier account.
    /// </summary>
    public Task<PurchaseResult> PayAsync(CreateSupplierPaymentRequest r, CancellationToken ct = default) => RunAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Amount <= 0)
        {
            return PurchaseResult.Fail("payment.amount", "Enter an amount above zero.");
        }

        var vendor = await db.Set<Vendor>().AsNoTracking().FirstOrDefaultAsync(v => v.Id == r.VendorId, ct).ConfigureAwait(false);
        if (vendor is null)
        {
            return PurchaseResult.Fail("payment.vendor", "Choose the supplier.");
        }

        var bills = await db.Set<PurchaseDocument>().Where(d => d.VendorId == vendor.Id && d.Type == PurchaseDocType.Bill && d.Status == PurchaseDocStatus.Open)
            .OrderBy(d => d.DueDate ?? d.Date).ThenBy(d => d.Date).ToListAsync(ct).ConfigureAwait(false);
        var paid = await PaidByDocumentAsync(bills.Select(b => b.Id).ToList(), ct).ConfigureAwait(false);
        var allocations = new List<(PurchaseDocument Bill, decimal Amount)>();
        if (r.Allocations is { Count: > 0 } given)
        {
            foreach (var a in given)
            {
                var bill = bills.FirstOrDefault(b => b.Id == a.DocumentId);
                if (bill is null || a.Amount <= 0 || a.Amount > bill.Total - paid.GetValueOrDefault(bill.Id))
                {
                    return PurchaseResult.Fail("payment.allocation", "Each allocation must be an open bill of this supplier, up to what is still owed on it.");
                }

                allocations.Add((bill, R(a.Amount)));
            }

            if (allocations.Sum(a => a.Amount) > r.Amount)
            {
                return PurchaseResult.Fail("payment.over_allocated", "The allocations are more than the payment.");
            }
        }
        else
        {
            var left = r.Amount;
            foreach (var bill in bills)
            {
                var owed = bill.Total - paid.GetValueOrDefault(bill.Id);
                if (left <= 0 || owed <= 0)
                {
                    continue;
                }

                var take = Math.Min(left, owed);
                allocations.Add((bill, take));
                left -= take;
            }
        }

        var date = r.Date ?? Today;
        var number = await numbering.NextAsync(PaymentSeries, date, null, ct).ConfigureAwait(false);
        var payment = new SupplierPayment(number, vendor.Id, date, r.MoneyAccountId, R(r.Amount)) { Reference = Clean(r.Reference, 100), Note = Clean(r.Note, 500) };
        db.Add(payment);
        foreach (var (bill, amount) in allocations)
        {
            db.Add(new PaymentAllocation(payment.Id, bill.Id, amount));
        }

        db.Add(new VendorEntry(vendor.Id, date, null, PaymentSource, payment.Id, number, payment.Amount, 0));
        treasury.Post(new MoneyPost(PaymentSource, payment.Id, date, null, number,
            [new MoneyLine(r.MoneyAccountId, false, (int)MoneyKindCode.SupplierPayment, payment.Amount, null, payment.Reference ?? vendor.Name)]));

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        foreach (var bill in allocations.Select(a => a.Bill).Distinct())
        {
            await RefreshStatusAsync(bill.Id, ct).ConfigureAwait(false);
        }

        return PurchaseResult.Ok(payment.Id, number);
    }, ct);

    /// <summary>Undoes a payment: the money comes back into its account, the bills open again.</summary>
    public Task<PurchaseResult> VoidPaymentAsync(Guid id, CancellationToken ct = default) => RunAsync(async () =>
    {
        var payment = await db.Set<SupplierPayment>().FirstOrDefaultAsync(p => p.Id == id, ct).ConfigureAwait(false);
        if (payment is null || payment.VoidedAtUtc is not null)
        {
            return PurchaseResult.Fail("payment.not_found", "Payment not found or already voided.");
        }

        payment.VoidedAtUtc = clock.UtcNow.UtcDateTime;
        db.Add(new VendorEntry(payment.VendorId, Today, null, PaymentSource, payment.Id, payment.Number, 0, payment.Amount));
        treasury.Post(new MoneyPost(PaymentSource, payment.Id, Today, null, payment.Number,
            [new MoneyLine(payment.MoneyAccountId, true, (int)MoneyKindCode.SupplierPayment, payment.Amount, null, payment.Reference)]));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        foreach (var bill in await db.Set<PaymentAllocation>().AsNoTracking().Where(a => a.PaymentId == id).Select(a => a.DocumentId).Distinct().ToListAsync(ct).ConfigureAwait(false))
        {
            await RefreshStatusAsync(bill, ct).ConfigureAwait(false);
        }

        return PurchaseResult.Ok(payment.Id, payment.Number);
    }, ct);

    public async Task<IReadOnlyList<SupplierPaymentDto>> PaymentsAsync(Guid? vendorId, CancellationToken ct = default)
    {
        var payments = await db.Set<SupplierPayment>().AsNoTracking().Where(p => vendorId == null || p.VendorId == vendorId).OrderByDescending(p => p.Date)
            .ThenByDescending(p => p.CreatedAtUtc).Take(500).ToListAsync(ct).ConfigureAwait(false);
        var ids = payments.Select(p => p.Id).ToList();
        var allocations = (await db.Set<PaymentAllocation>().AsNoTracking().Where(a => ids.Contains(a.PaymentId)).ToListAsync(ct).ConfigureAwait(false)).ToLookup(a => a.PaymentId);
        var vendorIds = payments.Select(p => p.VendorId).Distinct().ToList();
        var names = await db.Set<Vendor>().AsNoTracking().Where(v => vendorIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Name, ct).ConfigureAwait(false);
        return payments.Select(p => new SupplierPaymentDto(p.Id, p.Number, p.VendorId, names.GetValueOrDefault(p.VendorId) ?? "?", p.Date, p.MoneyAccountId, p.Amount,
            p.Reference, p.VoidedAtUtc is not null, allocations[p.Id].Select(a => new AllocationRequest(a.DocumentId, a.Amount)).ToList())).ToList();
    }

    // ---- helpers -----------------------------------------------------------------------------

    private static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    private static string? Clean(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= max ? s.Trim() : s.Trim()[..max];

    /// <summary>One transaction per action; a failure rolls everything back (stock, money, supplier account, journals).</summary>
    private async Task<PurchaseResult> RunAsync(Func<Task<PurchaseResult>> work, CancellationToken ct)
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
