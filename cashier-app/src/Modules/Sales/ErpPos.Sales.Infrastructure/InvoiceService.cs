using System.Globalization;
using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Domain;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;

namespace ErpPos.Sales.Infrastructure;

/// <summary>For the POS audit: who approved each approval id (looked up by the Identity side).</summary>
public delegate Task<IReadOnlyDictionary<Guid, Guid>> ApprovalApprovers(IReadOnlyCollection<Guid> approvalIds, CancellationToken cancellationToken);

/// <summary>
/// Invoices from POS documents (PHASE-02 part 6): FT for a credit sale (issued with it), FR for a
/// cash sale when a customer with NUIT asks. The invoice is a fiscal document over the sale; money,
/// stock and journals stay with the sale. Plus the POS audit list (voids, returns, approvals).
/// </summary>
public sealed class InvoiceService(ErpPosDbContext db, IDocumentNumbering numbering, IClock clock, ICurrentActor actor, IDocumentBrandingSource branding)
{
    public const string InvoiceSeries = "invoice";
    public const string InvoiceReceiptSeries = "invoice_receipt";

    public async Task<InvoiceResult> IssueAsync(Guid saleId, IssueInvoiceRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var sale = await db.Set<PosSale>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == saleId, ct).ConfigureAwait(false);
        if (sale is null)
        {
            return InvoiceResult.Fail("invoice.not_found", "Sale not found.");
        }

        if (await db.Set<Invoice>().AsNoTracking().FirstOrDefaultAsync(i => i.SaleId == saleId, ct).ConfigureAwait(false) is { } existing)
        {
            return new InvoiceResult(true, null, null, existing.Id, existing.Number); // one per document; asking again gives the same one
        }

        if (sale.Status != PosSaleStatus.Completed || sale.DocumentType is not (PosDocumentType.CashSale or PosDocumentType.CreditSale))
        {
            return InvoiceResult.Fail("invoice.document", "Only a completed cash or credit sale can get an invoice.");
        }

        var customerId = sale.DocumentType == PosDocumentType.CreditSale ? sale.CustomerId : r.CustomerId ?? sale.CustomerId;
        var customer = customerId is { } cid ? await db.Set<Customer>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct).ConfigureAwait(false) : null;
        if (customer is null || customer.IsWalkIn)
        {
            return InvoiceResult.Fail("invoice.customer", "Choose the customer the invoice is for (not the walk-in customer).");
        }

        var kind = sale.DocumentType == PosDocumentType.CreditSale ? InvoiceKind.Invoice : InvoiceKind.InvoiceReceipt;
        var date = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var number = await numbering.NextAsync(kind == InvoiceKind.Invoice ? InvoiceSeries : InvoiceReceiptSeries, date, null, ct).ConfigureAwait(false);
        var invoice = new Invoice(kind, number, sale.Id, customer.Id, date, clock.UtcNow.UtcDateTime)
        {
            SaleNumber = sale.Number,
            BranchId = sale.BranchId,
            CustomerName = customer.Name,
            CustomerTaxNumber = customer.TaxNumber,
            CustomerAddress = customer.Address,
            DueDate = sale.CreditDueDate,
            NetTotal = sale.NetTotal,
            TaxTotal = sale.TaxTotal,
            Total = sale.Total,
            IssuedBy = actor.UserId,
        };
        db.Add(invoice);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // Two PCs asked at the same moment: the unique sale index kept one; return it.
            db.ChangeTracker.Clear();
            var kept = await db.Set<Invoice>().AsNoTracking().FirstAsync(i => i.SaleId == saleId, ct).ConfigureAwait(false);
            return new InvoiceResult(true, null, null, kept.Id, kept.Number);
        }

        return new InvoiceResult(true, null, null, invoice.Id, invoice.Number);
    }

    /// <summary>Called when the sale is voided (inside its transaction): the invoice is voided with it.</summary>
    public static async Task VoidForSaleAsync(ErpPosDbContext db, Guid saleId, DateTime nowUtc, CancellationToken ct)
    {
        var invoice = await db.Set<Invoice>().FirstOrDefaultAsync(i => i.SaleId == saleId, ct).ConfigureAwait(false);
        if (invoice is { Status: InvoiceStatus.Issued })
        {
            (invoice.Status, invoice.VoidedAtUtc) = (InvoiceStatus.Voided, nowUtc);
        }
    }

    public async Task<IReadOnlyList<InvoiceDto>> ListAsync(DateOnly from, DateOnly to, Guid? customerId, string? q, CancellationToken ct = default)
    {
        var query = db.Set<Invoice>().AsNoTracking().Where(i => i.Date >= from && i.Date <= to && (customerId == null || i.CustomerId == customerId));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var t = q.Trim();
            query = query.Where(i => i.Number.Contains(t) || i.SaleNumber.Contains(t) || i.CustomerName.Contains(t) || (i.CustomerTaxNumber != null && i.CustomerTaxNumber.Contains(t)));
        }

        return (await query.OrderByDescending(i => i.Date).ThenByDescending(i => i.IssuedAtUtc).Take(500).ToListAsync(ct).ConfigureAwait(false)).Select(Dto).ToList();
    }

    public async Task<InvoiceDto?> GetAsync(Guid id, CancellationToken ct = default) =>
        await db.Set<Invoice>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct).ConfigureAwait(false) is { } i ? Dto(i) : null;

    public async Task<InvoiceDto?> ForSaleAsync(Guid saleId, CancellationToken ct = default) =>
        await db.Set<Invoice>().AsNoTracking().FirstOrDefaultAsync(i => i.SaleId == saleId, ct).ConfigureAwait(false) is { } i ? Dto(i) : null;

    private static InvoiceDto Dto(Invoice i) => new(i.Id, (int)i.Kind, i.Number, (int)i.Status, i.SaleId, i.SaleNumber, i.CustomerId, i.CustomerName,
        i.CustomerTaxNumber, i.Date, i.DueDate, i.NetTotal, i.TaxTotal, i.Total);

    // ---- print (A4) --------------------------------------------------------------------------

    public async Task<RenderedDocument?> PrintAsync(Guid id, bool copy, CancellationToken ct = default)
    {
        var inv = await db.Set<Invoice>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct).ConfigureAwait(false);
        if (inv is null)
        {
            return null;
        }

        var lines = await db.Set<PosSaleLine>().AsNoTracking().Where(l => l.SaleId == inv.SaleId).OrderBy(l => l.LineNo).ToListAsync(ct).ConfigureAwait(false);
        var taxes = (await db.Set<PosSaleTax>().AsNoTracking().Where(t => t.SaleId == inv.SaleId).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(t => t.RatePercent).OrderBy(g => g.Key).Select(g => (Rate: g.Key, Base: g.Sum(x => x.BaseAmount), Tax: g.Sum(x => x.TaxAmount))).ToList();
        var lineRates = (await db.Set<PosSaleTax>().AsNoTracking().Where(t => t.SaleId == inv.SaleId).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(t => t.LineId).ToDictionary(g => g.Key, g => g.Sum(t => t.RatePercent));
        var sale = await db.Set<PosSale>().AsNoTracking().FirstAsync(s => s.Id == inv.SaleId, ct).ConfigureAwait(false);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var pt = b.Language.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        string W(string en, string p) => pt ? p : en;
        string M(decimal v) => Layouts.Money(v, b.Language);
        string Q(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        var title = inv.Kind == InvoiceKind.Invoice ? W("Invoice", "Fatura") : W("Invoice-receipt", "Fatura-recibo");

        return Layouts.A4(b, title, inv.Number, inv.Date, c => c.Column(col =>
        {
            col.Spacing(3);
            if (copy)
            {
                col.Item().AlignRight().Text(W("COPY", "2ª VIA")).Bold();
            }

            if (inv.Status == InvoiceStatus.Voided)
            {
                col.Item().AlignRight().Text(W("VOIDED", "ANULADA")).FontColor(Colors.Red.Medium).Bold();
            }

            col.Item().Row(row =>
            {
                row.RelativeItem().Column(cc =>
                {
                    cc.Item().Text(W("Customer", "Cliente")).FontSize(8).FontColor(Colors.Grey.Darken1);
                    cc.Item().Text(inv.CustomerName).Bold();
                    if (!string.IsNullOrWhiteSpace(inv.CustomerTaxNumber))
                    {
                        cc.Item().Text($"NUIT: {inv.CustomerTaxNumber}");
                    }

                    if (!string.IsNullOrWhiteSpace(inv.CustomerAddress))
                    {
                        cc.Item().Text(inv.CustomerAddress);
                    }
                });
                row.ConstantItem(200).Column(cc =>
                {
                    cc.Item().Text($"{W("POS document", "Documento POS")}: {inv.SaleNumber}");
                    if (inv.DueDate is { } due)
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
                    cd.ConstantColumn(45);
                    cd.ConstantColumn(70);
                    cd.ConstantColumn(55);
                    cd.ConstantColumn(40);
                    cd.ConstantColumn(80);
                });
                foreach (var (h, right) in new[] { (W("Description", "Descrição"), false), (W("Qty", "Qtd"), true), (W("Unit price", "Preço unit."), true),
                             (W("Discount", "Desconto"), true), (W("VAT", "IVA"), true), (W("Total", "Total"), true) })
                {
                    var cell = t.Cell().BorderBottom(0.8f).PaddingBottom(2);
                    (right ? cell.AlignRight() : cell).Text(h).Bold();
                }

                foreach (var l in lines)
                {
                    t.Cell().PaddingVertical(2).Text($"{l.Code}  {l.Description}");
                    t.Cell().PaddingVertical(2).AlignRight().Text(Q(l.Qty));
                    t.Cell().PaddingVertical(2).AlignRight().Text(M(l.UnitPrice));
                    t.Cell().PaddingVertical(2).AlignRight().Text(l.Discount == 0 ? string.Empty : M(l.Discount));
                    t.Cell().PaddingVertical(2).AlignRight().Text($"{lineRates.GetValueOrDefault(l.Id):0.##}%");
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

                if (sale.CartDiscount > 0)
                {
                    Row(W("Discount", "Desconto"), "-" + M(sale.CartDiscount));
                }

                Row(W("Net", "Valor líquido"), M(inv.NetTotal));
                foreach (var (rate, baseAmount, tax) in taxes)
                {
                    Row($"{W("VAT", "IVA")} {rate:0.##}% ({W("base", "base")} {M(baseAmount)})", M(tax));
                }

                Row(W("Total", "Total"), $"{M(inv.Total)} {b.Currency}", bold: true);
                if (inv.Kind == InvoiceKind.InvoiceReceipt)
                {
                    Row(W("Paid", "Pago"), M(sale.Paid));
                }
            });
        }));
    }

    // ---- POS audit ---------------------------------------------------------------------------

    /// <summary>
    /// Sensitive POS events over a period (LOGIN-POS-SECURITY): voids, returns and every document
    /// that needed a manager (discount, credit over the limit, negative stock), with who did and who approved.
    /// </summary>
    public async Task<IReadOnlyList<PosAuditRowDto>> AuditAsync(DateOnly from, DateOnly to, Guid? tillId, UserNames names, ApprovalApprovers approvers,
        CancellationToken ct = default)
    {
        var sales = await db.Set<PosSale>().AsNoTracking()
            .Where(s => (tillId == null || s.TillId == tillId)
                        && ((s.BusinessDate >= from && s.BusinessDate <= to && (s.DocumentType == PosDocumentType.Return || s.DiscountApprovalId != null
                                                                              || s.CreditApprovalId != null || s.NegativeApprovalId != null))
                            || (s.VoidedAtUtc != null && s.VoidedAtUtc >= from.ToDateTime(TimeOnly.MinValue) && s.VoidedAtUtc < to.AddDays(1).ToDateTime(TimeOnly.MinValue))))
            .ToListAsync(ct).ConfigureAwait(false);
        var tills = await db.Set<Till>().AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct).ConfigureAwait(false);
        var rows = new List<(DateTime At, string Kind, PosSale Sale, decimal Amount, string? Reason, Guid? User, Guid? Approval)>();
        foreach (var s in sales)
        {
            var inPeriod = s.BusinessDate >= from && s.BusinessDate <= to;
            if (s.VoidedAtUtc is { } voided && DateOnly.FromDateTime(voided) >= from && DateOnly.FromDateTime(voided) <= to)
            {
                rows.Add((voided, "void", s, s.Total, s.VoidReason, s.VoidedBy, s.VoidApprovalId));
            }

            if (!inPeriod)
            {
                continue;
            }

            if (s.DocumentType == PosDocumentType.Return)
            {
                rows.Add((s.SoldAtUtc, "return", s, s.Total, s.Note, s.UserId, null));
            }

            if (s.DiscountApprovalId is { } d)
            {
                rows.Add((s.SoldAtUtc, "discount", s, s.CartDiscount, null, s.UserId, d));
            }

            if (s.CreditApprovalId is { } c)
            {
                rows.Add((s.SoldAtUtc, "credit", s, s.Total, null, s.UserId, c));
            }

            if (s.NegativeApprovalId is { } n)
            {
                rows.Add((s.SoldAtUtc, "negative_stock", s, s.Total, null, s.UserId, n));
            }
        }

        var approvalIds = rows.Select(r => r.Approval).OfType<Guid>().Distinct().ToList();
        var approvedBy = approvalIds.Count == 0 ? new Dictionary<Guid, Guid>() : await approvers(approvalIds, ct).ConfigureAwait(false);
        var userIds = rows.Select(r => r.User).OfType<Guid>().Concat(approvedBy.Values).Distinct().ToList();
        var userNames = userIds.Count == 0 ? new Dictionary<Guid, string>() : await names(userIds, ct).ConfigureAwait(false);
        return rows.OrderByDescending(r => r.At).Select(r =>
        {
            Guid? approver = r.Approval is { } a && approvedBy.TryGetValue(a, out var by) ? by : null;
            return new PosAuditRowDto(r.At, r.Kind, r.Sale.Id, r.Sale.Number, r.Sale.TillId, tills.GetValueOrDefault(r.Sale.TillId) ?? "?", r.Amount, r.Reason,
                r.User, r.User is { } u ? userNames.GetValueOrDefault(u) : null, approver, approver is { } ap ? userNames.GetValueOrDefault(ap) : null);
        }).ToList();
    }
}
