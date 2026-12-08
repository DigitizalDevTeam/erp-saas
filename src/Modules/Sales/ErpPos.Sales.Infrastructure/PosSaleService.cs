using System.Text.Json;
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
/// Asks whether the current user may do a sensitive POS action, with a manager approval if one was
/// sent (LOGIN-POS-SECURITY: Yes / With approval / No). Given by the API layer (Identity module).
/// </summary>
public delegate Task<bool> AuthorizeAction(string action, Guid? approvalId, CancellationToken cancellationToken);

/// <summary>
/// POS documents (erp-saas behaviour, with the plan's fixes): cash sale #PDV, credit sale #CRD,
/// internal consumption #INT and returns #DEV, numbered per document type + till + year without
/// gaps. Stock leaves through the consumption resolver (options, kits, recipes) at average cost;
/// voids and returns reverse the exact movements. Everything of one document is saved in one
/// transaction; a document sent twice (same client order id) is saved once.
/// </summary>
public sealed class PosSaleService(ErpPosDbContext db, IStockGateway stock, IDocumentNumbering numbering, ITaxDirectory taxDirectory,
    SalesSetupService setup, CustomerService customers, IClock clock, ICurrentActor actor, ITreasuryGateway treasury)
{
    public const string SourceType = "pos_sale";

    /// <summary>Stock taken per restaurant order line (source id = the line id), so lines can move between checks.</summary>
    public const string PerLineStock = "rest_line";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static string SeriesFor(PosDocumentType type) => type switch
    {
        PosDocumentType.CreditSale => "pos_credit_sale",
        PosDocumentType.Internal => "pos_internal",
        PosDocumentType.Return => "pos_return",
        _ => "pos_cash_sale",
    };

    // ---- pricing ------------------------------------------------------------------------------

    private sealed record Priced(PosLineRequest Request, ProductPricing Pricing, decimal UnitPrice, bool Overridden, IReadOnlyList<SaleMath.TaxRate> Taxes);

    private async Task<(Priced? Line, PosSaleResult? Error)> PriceAsync(PosLineRequest l, Guid warehouseId, Guid branchId, PriceLevel? level,
        Dictionary<Guid, TaxDto> taxes, CancellationToken ct)
    {
        if (l.Qty <= 0 || l.Discount < 0 || l.UnitPrice < 0)
        {
            return (null, PosSaleResult.Fail("pos.line", "Quantities must be above zero; prices and discounts can't be negative."));
        }

        var p = await stock.PricingAsync(l.ProductId, l.VariantId, l.Options, l.WarehouseId ?? warehouseId, ct).ConfigureAwait(false);
        if (p is null || !p.IsActive)
        {
            return (null, PosSaleResult.Fail("pos.product", "A product isn't available for sale."));
        }

        // Branch price (variant, then product) replaces the product price; options keep their price.
        var variant = l.VariantId ?? Guid.Empty;
        var branchPrice = await db.Set<BranchPrice>().AsNoTracking()
            .Where(b => b.BranchId == branchId && b.ProductId == l.ProductId && (b.VariantId == variant || b.VariantId == Guid.Empty) && !b.IsDeleted)
            .OrderByDescending(b => b.VariantId == variant).Select(b => (decimal?)b.Price).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var unit = (branchPrice ?? (p.UnitPrice - p.OptionsPrice)) + p.OptionsPrice;

        // Customer price level (erp-saas): percent or amount off each unit.
        if (level is { IsActive: true })
        {
            unit = level.Kind == PriceLevelKind.Percent ? unit * (1 - (level.Value / 100m)) : Math.Max(0, unit - level.Value);
        }

        unit = SaleMath.Round(unit);
        var overridden = l.UnitPrice is { } typed && typed != unit;
        var rates = p.TaxCodeIds.Where(taxes.ContainsKey).Select(id => new SaleMath.TaxRate(id, taxes[id].Code, taxes[id].RatePercent)).ToList();
        return (new Priced(l, p, overridden ? l.UnitPrice!.Value : unit, overridden, rates), null);
    }

    public async Task<IReadOnlyList<QuotedLine>> QuoteAsync(QuoteRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var till = await setup.CurrentTillAsync(ct).ConfigureAwait(false);
        var warehouse = r.WarehouseId ?? till?.WarehouseId ?? Guid.Empty;
        var level = await LevelOfAsync(r.CustomerId, ct).ConfigureAwait(false);
        var taxes = await TaxesAsync(ct).ConfigureAwait(false);
        var list = new List<QuotedLine>();
        foreach (var l in r.Lines)
        {
            var (line, _) = await PriceAsync(l with { UnitPrice = null }, warehouse, till?.BranchId ?? Guid.Empty, level, taxes, ct).ConfigureAwait(false);
            if (line is not null)
            {
                list.Add(new QuotedLine(l.ProductId, l.VariantId, line.Pricing.Code, line.Pricing.Name, line.UnitPrice, line.Pricing.PriceIncludesTax,
                    line.Taxes.Sum(t => t.RatePercent), line.Pricing.IsActive));
            }
        }

        return list;
    }

    // ---- sale ---------------------------------------------------------------------------------

    public Task<PosSaleResult> CreateAsync(CreatePosSaleRequest r, AuthorizeAction authorize, CancellationToken ct = default) => CreateAsync(r, authorize, null, ct);

    /// <param name="prepaid">Stock already left with another document (a restaurant order sent to the kitchen): the sale keeps those lines' ids and costs.</param>
    public async Task<PosSaleResult> CreateAsync(CreatePosSaleRequest r, AuthorizeAction authorize, PrepaidStock? prepaid, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(r);
        ArgumentNullException.ThrowIfNull(authorize);
        if (await db.Set<PosSale>().AsNoTracking().FirstOrDefaultAsync(s => s.ClientOrderId == r.ClientOrderId, ct).ConfigureAwait(false) is { } done)
        {
            return new PosSaleResult(true, null, null, done.Id, done.Number, done.Total, done.Change); // sent again (retry / offline upload)
        }

        if (!Enum.IsDefined(typeof(PosDocumentType), r.DocumentType) || r.DocumentType == (int)PosDocumentType.Return)
        {
            return PosSaleResult.Fail("pos.document_type", "Unknown document type.");
        }

        var type = (PosDocumentType)r.DocumentType;
        if (r.Lines.Count == 0 || r.CartDiscount < 0 || r.Tip < 0)
        {
            return PosSaleResult.Fail("pos.empty", "Add at least one product; discount and tip can't be negative.");
        }

        await setup.EnsureDefaultsAsync(ct).ConfigureAwait(false);
        var till = await setup.CurrentTillAsync(ct).ConfigureAwait(false);
        if (till is not { IsActive: true })
        {
            return PosSaleResult.Fail("pos.till", "This PC isn't an active till.");
        }

        var warehouse = r.WarehouseId ?? till.WarehouseId;
        if (warehouse is null)
        {
            return PosSaleResult.Fail("pos.warehouse", "Choose the warehouse this till sells from (POS setup).");
        }

        // erp-saas: no sale without an open shift, none on a closed day.
        var shift = await treasury.OpenSessionAsync(till.Id, ct).ConfigureAwait(false);
        if (shift is null)
        {
            return PosSaleResult.Fail("pos.no_shift", "Open the shift on this till first.");
        }

        if (await treasury.IsDayClosedAsync(till.BranchId, DateOnly.FromDateTime(clock.UtcNow.UtcDateTime), ct).ConfigureAwait(false))
        {
            return PosSaleResult.Fail("pos.day_closed", "The day is closed for this branch.");
        }

        var settings = await setup.SettingsAsync(ct).ConfigureAwait(false);
        var customerId = r.CustomerId ?? (type == PosDocumentType.CashSale ? settings.WalkInCustomerId : null);
        var customer = customerId is { } cid ? await db.Set<Customer>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid && !c.IsDeleted, ct).ConfigureAwait(false) : null;
        if (customerId is not null && customer is not { IsActive: true })
        {
            return PosSaleResult.Fail("pos.customer", "The customer isn't active.");
        }

        if (type == PosDocumentType.CreditSale && customer is null or { IsWalkIn: true })
        {
            return PosSaleResult.Fail("pos.credit_customer", "A credit sale needs a named customer.");
        }

        // Internal consumption: stock at cost, nothing to pay (erp-saas).
        if (type == PosDocumentType.Internal && (r.Payments.Count > 0 || r.Tip > 0 || r.CartDiscount > 0 || r.Lines.Any(l => l.Discount > 0 || l.UnitPrice is not null)))
        {
            return PosSaleResult.Fail("pos.internal", "Internal consumption has no payment, tip, discount or price change.");
        }

        if (type == PosDocumentType.CreditSale && r.Payments.Count > 0)
        {
            return PosSaleResult.Fail("pos.credit_payment", "A credit sale goes on the customer's account; take payments as a cash sale.");
        }

        var level = customer?.PriceLevelId is { } lid ? await db.Set<PriceLevel>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == lid, ct).ConfigureAwait(false) : null;
        var taxes = await TaxesAsync(ct).ConfigureAwait(false);
        var priced = new List<Priced>();
        foreach (var l in r.Lines)
        {
            var (line, error) = await PriceAsync(l, warehouse.Value, till.BranchId, type == PosDocumentType.Internal ? null : level, taxes, ct).ConfigureAwait(false);
            if (error is not null)
            {
                return error;
            }

            priced.Add(line!);
        }

        Guid? Approval(string action) => r.Approvals?.FirstOrDefault(a => a.Action == action)?.ApprovalId;
        if (priced.Any(p => p.Overridden) && !await authorize(SalesPermissions.PriceOverride, Approval(SalesPermissions.PriceOverride), ct).ConfigureAwait(false))
        {
            return PosSaleResult.NeedsApproval(SalesPermissions.PriceOverride, "Changing a price needs a manager.");
        }

        // Discounts: line discounts + cart discount, capped by the gross; above the limit needs a manager.
        var gross = priced.Sum(p => SaleMath.Round(p.Request.Qty * p.UnitPrice));
        var lineDiscounts = priced.Sum(p => p.Request.Discount);
        if (lineDiscounts + r.CartDiscount > gross || priced.Any(p => p.Request.Discount > SaleMath.Round(p.Request.Qty * p.UnitPrice)))
        {
            return PosSaleResult.Fail("pos.discount", "The discount is bigger than the amount.");
        }

        Guid? discountApproval = null;
        if (gross > 0 && (lineDiscounts + r.CartDiscount) / gross * 100 > settings.MaxDiscountPercent)
        {
            discountApproval = Approval(SalesPermissions.DiscountOverLimit);
            if (!await authorize(SalesPermissions.DiscountOverLimit, discountApproval, ct).ConfigureAwait(false))
            {
                return PosSaleResult.NeedsApproval(SalesPermissions.DiscountOverLimit, $"A discount above {settings.MaxDiscountPercent:0.##} % needs a manager.");
            }
        }

        var negativeApproval = Approval(SalesPermissions.NegativeStock);
        if (negativeApproval is not null && !await authorize(SalesPermissions.NegativeStock, negativeApproval, ct).ConfigureAwait(false))
        {
            negativeApproval = null;
        }

        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        return await SalesTransaction.RunAsync(db, async () =>
        {
            var number = await numbering.NextForTillAsync(SeriesFor(type), today, till.Id, till.Code, ct).ConfigureAwait(false);
            var sale = new PosSale(type, till.BranchId, till.Id, warehouse.Value, today, r.SoldAtUtc ?? clock.UtcNow.UtcDateTime, actor.UserId)
            {
                Number = number,
                CustomerId = customerId,
                ClientOrderId = r.ClientOrderId,
                Note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim(),
                CartDiscount = r.CartDiscount,
                Tip = r.Tip,
                DiscountApprovalId = discountApproval,
                NegativeApprovalId = negativeApproval,
                ShiftId = shift.Id,
            };
            db.Add(sale);

            (sale.StockSourceType, sale.StockSourceId) = (prepaid?.SourceType, prepaid?.SourceId);
            var lines = priced.Select((p, i) =>
            {
                var l = prepaid is null
                    ? new PosSaleLine(sale.Id, i + 1, p.Pricing.ProductId, p.Pricing.VariantId, p.Pricing.Code, Describe(p), p.Request.Qty, p.Pricing.UnitId,
                        p.Request.WarehouseId ?? warehouse.Value)
                    : new PosSaleLine(prepaid.LineIds[i], sale.Id, i + 1, p.Pricing.ProductId, p.Pricing.VariantId, p.Pricing.Code, Describe(p), p.Request.Qty,
                        p.Pricing.UnitId, p.Request.WarehouseId ?? warehouse.Value);
                l.UnitPrice = p.UnitPrice;
                l.PriceIncludesTax = p.Pricing.PriceIncludesTax;
                l.OptionsJson = p.Request.Options is { Count: > 0 } || p.Request.Substitutions is { Count: > 0 }
                    ? JsonSerializer.Serialize(new { options = p.Request.Options, substitutions = p.Request.Substitutions }, Json) : null;
                return l;
            }).ToList();
            db.AddRange(lines);

            // Stock out (cost per line comes back); short stock asks for a manager unless approved.
            var issued = prepaid is not null ? new SaleStockResult(true, null, null, lines.Select((l, i) => (l.Id, prepaid.Costs[i])).ToDictionary(c => c.Id, c => c.Item2))
                : await stock.IssueAsync(new SaleStockRequest(SourceType, sale.Id, today, type == PosDocumentType.Internal,
                lines.Select((l, i) => new SaleStockLine(l.Id, l.WarehouseId,
                    new SaleLineRequest(l.ProductId, l.VariantId, l.Qty, priced[i].Request.Options, priced[i].Request.Substitutions))).ToList(),
                negativeApproval), ct).ConfigureAwait(false);
            if (!issued.Success)
            {
                return issued.ErrorCode == "stock.short" && negativeApproval is null
                    ? PosSaleResult.NeedsApproval(SalesPermissions.NegativeStock, issued.ErrorMessage ?? "Not enough stock.")
                    : PosSaleResult.Fail(issued.ErrorCode ?? "stock.failed", issued.ErrorMessage ?? "Stock could not be updated.");
            }

            foreach (var l in lines)
            {
                l.CostAmount = issued.CostByLine.GetValueOrDefault(l.Id);
            }

            // Amounts: internal consumption is valued at cost without tax; otherwise price, discounts and tax.
            var weights = lines.Select((l, i) => SaleMath.Round(l.Qty * l.UnitPrice) - priced[i].Request.Discount).ToList();
            var cartShares = SaleMath.Spread(r.CartDiscount, weights);
            for (var i = 0; i < lines.Count; i++)
            {
                var l = lines[i];
                if (type == PosDocumentType.Internal)
                {
                    l.UnitPrice = l.Qty == 0 ? 0 : Math.Round(l.CostAmount / l.Qty, 4);
                    l.PriceIncludesTax = false;
                    (l.Discount, l.NetAmount, l.TaxAmount, l.Total) = (0, SaleMath.Round(l.CostAmount), 0, SaleMath.Round(l.CostAmount));
                    continue;
                }

                var amounts = SaleMath.Line(l.Qty, l.UnitPrice, priced[i].Request.Discount + cartShares[i], l.PriceIncludesTax, priced[i].Taxes);
                (l.Discount, l.NetAmount, l.TaxAmount, l.Total) = (amounts.Discount, amounts.Net, amounts.Tax, amounts.Total);
                db.AddRange(amounts.Taxes.Where(t => t.TaxAmount != 0 || t.RatePercent == 0)
                    .Select(t => new PosSaleTax(sale.Id, l.Id, t.TaxCodeId, t.Code, t.RatePercent, t.BaseAmount, t.TaxAmount)));
            }

            sale.NetTotal = lines.Sum(l => l.NetAmount);
            sale.TaxTotal = lines.Sum(l => l.TaxAmount);
            sale.Total = lines.Sum(l => l.Total);
            sale.CostTotal = lines.Sum(l => l.CostAmount);

            if (type == PosDocumentType.CashSale)
            {
                var paid = await PaymentsAsync(sale, r.Payments, sale.Total + sale.Tip, shift, ct).ConfigureAwait(false);
                if (paid is not null)
                {
                    return paid;
                }
            }
            else if (type == PosDocumentType.CreditSale)
            {
                // erp-saas "give pos credit": only allowed users (or with a manager approval) sell on account.
                if (!await authorize(SalesPermissions.CreditPayment, Approval(SalesPermissions.CreditPayment), ct).ConfigureAwait(false))
                {
                    return PosSaleResult.NeedsApproval(SalesPermissions.CreditPayment, "Credit payment needs permission.");
                }

                var balance = await customers.BalanceAsync(customer!.Id, ct).ConfigureAwait(false);
                var over = (customer.CreditLimit > 0 && balance!.Outstanding + sale.Total > customer.CreditLimit) || balance!.Overdue > 0;
                if (over)
                {
                    sale.CreditApprovalId = Approval(SalesPermissions.CreditOverLimit);
                    if (!await authorize(SalesPermissions.CreditOverLimit, sale.CreditApprovalId, ct).ConfigureAwait(false))
                    {
                        return PosSaleResult.NeedsApproval(SalesPermissions.CreditOverLimit, balance.Overdue > 0
                            ? "The customer has overdue invoices."
                            : $"Credit limit exceeded: {balance.Outstanding + sale.Total:N2} of {customer.CreditLimit:N2}.");
                    }
                }

                sale.CreditDueDate = today.AddDays(customer.CreditDays);
                db.Add(new CustomerEntry(customer.Id, today, sale.CreditDueDate, SourceType, sale.Id, sale.Number, sale.Total, 0));
            }

            ErpPos.Platform.Data.Platform.CloudEvents.QueueCloudEvent(db, "sale.completed", sale.Id, clock.UtcNow.UtcDateTime); // sent to ERP SaaS (same transaction)
            return new PosSaleResult(true, null, null, sale.Id, sale.Number, sale.Total, sale.Change);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Cash sale payments: non-cash can't exceed what's due; cash covers the rest and gives change.</summary>
    private async Task<PosSaleResult?> PaymentsAsync(PosSale sale, IReadOnlyList<PosPaymentRequest> payments, decimal due, CashSessionDto shift, CancellationToken ct)
    {
        var ids = payments.Select(p => p.PaymentMethodId).ToList();
        var methods = await db.Set<PaymentMethod>().AsNoTracking().Where(m => ids.Contains(m.Id) && m.IsActive).ToDictionaryAsync(m => m.Id, ct).ConfigureAwait(false);
        if (payments.Any(p => !methods.ContainsKey(p.PaymentMethodId) || p.Amount <= 0))
        {
            return PosSaleResult.Fail("pos.payment_method", "Choose active payment methods with amounts above zero.");
        }

        if (payments.Any(p => methods[p.PaymentMethodId].Kind == PaymentKind.Credit))
        {
            return PosSaleResult.Fail("pos.payment_credit", "To sell on account, use a credit sale.");
        }

        if (payments.Any(p => methods[p.PaymentMethodId].NeedsReference && string.IsNullOrWhiteSpace(p.Reference)))
        {
            return PosSaleResult.Fail("pos.payment_reference", "Enter the reference of the card / mobile payment.");
        }

        var nonCash = payments.Where(p => methods[p.PaymentMethodId].Kind != PaymentKind.Cash).Sum(p => p.Amount);
        var cash = payments.Where(p => methods[p.PaymentMethodId].Kind == PaymentKind.Cash).Sum(p => p.Amount);
        if (nonCash > due)
        {
            return PosSaleResult.Fail("pos.payment_over", "Card / mobile / transfer payments can't be more than the amount due.");
        }

        if (nonCash + cash < due)
        {
            return PosSaleResult.Fail("pos.payment_short", $"Payments are short by {due - nonCash - cash:N2}.");
        }

        sale.Change = nonCash + cash - due;
        var changeLeft = sale.Change;
        var money = new List<MoneyLine>();
        foreach (var p in payments)
        {
            var kind = methods[p.PaymentMethodId].Kind;
            var kept = p.Amount;
            if (kind == PaymentKind.Cash && changeLeft > 0)
            {
                var back = Math.Min(changeLeft, kept);
                kept -= back;
                changeLeft -= back;
            }

            if (kept > 0)
            {
                db.Add(new PosPayment(sale.Id, p.PaymentMethodId, kind, kept) { Reference = string.IsNullOrWhiteSpace(p.Reference) ? null : p.Reference.Trim() });
                if ((kind == PaymentKind.Cash ? shift.AccountId : methods[p.PaymentMethodId].AccountId) is { } account)
                {
                    money.Add(new MoneyLine(account, true, (int)MoneyKindCode.PosSale, kept, p.PaymentMethodId, p.Reference));
                }
            }
        }

        // One money path: cash into the drawer, card / mobile into their accounts (when set).
        treasury.Post(new MoneyPost(SourceType, sale.Id, sale.BusinessDate, shift.Id, sale.Number, money));
        sale.Paid = due;
        return null;
    }

    // ---- void ---------------------------------------------------------------------------------

    /// <summary>Cancels a document: exact stock reversal, account entry undone. Not when goods were already returned.</summary>
    public async Task<PosSaleResult> VoidAsync(Guid id, VoidSaleRequest r, Guid? approvalId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Reason))
        {
            return PosSaleResult.Fail("pos.void_reason", "Enter why the sale is cancelled.");
        }

        return await SalesTransaction.RunAsync(db, async () =>
        {
            var sale = await db.Set<PosSale>().FirstOrDefaultAsync(s => s.Id == id, ct).ConfigureAwait(false);
            if (sale is null)
            {
                return PosSaleResult.Fail("pos.not_found", "Sale not found.");
            }

            if (sale.Status == PosSaleStatus.Voided)
            {
                return PosSaleResult.Fail("pos.already_voided", "This sale is already cancelled.");
            }

            if (await db.Set<PosSaleLine>().AnyAsync(l => l.SaleId == id && l.ReturnedQty > 0, ct).ConfigureAwait(false)
                || await db.Set<PosSale>().AnyAsync(s => s.OriginalSaleId == id && s.Status == PosSaleStatus.Completed, ct).ConfigureAwait(false))
            {
                return PosSaleResult.Fail("pos.void_returned", "Goods of this sale were returned; it can't be cancelled.");
            }

            var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

            // Money paid goes back out of the drawer that is open on this till now.
            if (await treasury.HasMovementsAsync(SourceType, sale.Id, ct).ConfigureAwait(false))
            {
                var here = await setup.CurrentTillAsync(ct).ConfigureAwait(false);
                var open = here is null ? null : await treasury.OpenSessionAsync(here.Id, ct).ConfigureAwait(false);
                if (open is null)
                {
                    return PosSaleResult.Fail("pos.no_shift", "Open the shift on this till to give the money back.");
                }

                await treasury.ReverseAsync(SourceType, sale.Id, today, open.Id, ct).ConfigureAwait(false);
            }

            // A restaurant sale's stock left with its order lines: only the billed lines come back.
            var reversed = sale.StockSourceType is not null
                ? await ReturnStockAsync(sale, sale.Id, today,
                    (await db.Set<PosSaleLine>().AsNoTracking().Where(l => l.SaleId == sale.Id).Select(l => l.Id).ToListAsync(ct).ConfigureAwait(false))
                        .Select(id => new ReturnStockLine(id, id, 1)).ToList(), ct).ConfigureAwait(false)
                : await stock.ReverseAsync(SourceType, sale.Id, today, ct).ConfigureAwait(false);
            if (!reversed.Success)
            {
                return PosSaleResult.Fail(reversed.ErrorCode ?? "stock.failed", reversed.ErrorMessage ?? "Stock could not be reversed.");
            }

            if (sale.CustomerId is { } customer && await db.Set<CustomerEntry>().AnyAsync(e => e.SourceType == SourceType && e.SourceId == sale.Id, ct).ConfigureAwait(false))
            {
                var net = await db.Set<CustomerEntry>().Where(e => e.SourceType == SourceType && e.SourceId == sale.Id).SumAsync(e => e.Debit - e.Credit, ct).ConfigureAwait(false);
                db.Add(new CustomerEntry(customer, today, null, SourceType, sale.Id, sale.Number, net < 0 ? -net : 0, net > 0 ? net : 0));
            }

            if (sale.OriginalSaleId is { } original)
            {
                var returned = await db.Set<PosSaleLine>().Where(l => l.SaleId == sale.Id && l.OriginalLineId != null).ToListAsync(ct).ConfigureAwait(false);
                var originals = await db.Set<PosSaleLine>().Where(l => l.SaleId == original).ToListAsync(ct).ConfigureAwait(false);
                foreach (var l in returned)
                {
                    var o = originals.First(x => x.Id == l.OriginalLineId);
                    o.ReturnedQty -= l.Qty;
                }
            }

            await InvoiceService.VoidForSaleAsync(db, sale.Id, clock.UtcNow.UtcDateTime, ct).ConfigureAwait(false);
            (sale.Status, sale.VoidedAtUtc, sale.VoidedBy, sale.VoidReason, sale.VoidApprovalId) =
                (PosSaleStatus.Voided, clock.UtcNow.UtcDateTime, actor.UserId, r.Reason.Trim(), approvalId);
            ErpPos.Platform.Data.Platform.CloudEvents.QueueCloudEvent(db, "sale.voided", sale.Id, clock.UtcNow.UtcDateTime); // sent to ERP SaaS (same transaction)
            return new PosSaleResult(true, null, null, sale.Id, sale.Number, sale.Total);
        }, ct).ConfigureAwait(false);
    }

    // ---- returns ------------------------------------------------------------------------------

    /// <summary>
    /// Goods back against an earlier sale (#DEV): amounts in proportion to the original line, stock
    /// back with the same lots and cost; a credit sale credits the account, a cash sale refunds money.
    /// </summary>
    public async Task<PosSaleResult> ReturnAsync(CreateReturnRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (await db.Set<PosSale>().AsNoTracking().FirstOrDefaultAsync(s => s.ClientOrderId == r.ClientOrderId, ct).ConfigureAwait(false) is { } done)
        {
            return new PosSaleResult(true, null, null, done.Id, done.Number, done.Total);
        }

        if (r.Lines.Count == 0 || r.Lines.Any(l => l.Qty <= 0) || string.IsNullOrWhiteSpace(r.Reason))
        {
            return PosSaleResult.Fail("pos.return_lines", "Choose what comes back (quantities above zero) and why.");
        }

        var till = await setup.CurrentTillAsync(ct).ConfigureAwait(false);
        if (till is not { IsActive: true })
        {
            return PosSaleResult.Fail("pos.till", "This PC isn't an active till.");
        }

        var shift = await treasury.OpenSessionAsync(till.Id, ct).ConfigureAwait(false);
        return await SalesTransaction.RunAsync(db, async () =>
        {
            var original = await db.Set<PosSale>().FirstOrDefaultAsync(s => s.Id == r.OriginalSaleId, ct).ConfigureAwait(false);
            if (original is not { Status: PosSaleStatus.Completed } || original.DocumentType is PosDocumentType.Internal or PosDocumentType.Return)
            {
                return PosSaleResult.Fail("pos.return_original", "Only completed sales can be returned.");
            }

            var originalLines = await db.Set<PosSaleLine>().Where(l => l.SaleId == original.Id).ToDictionaryAsync(l => l.Id, ct).ConfigureAwait(false);
            if (r.Lines.Any(l => !originalLines.TryGetValue(l.OriginalLineId, out var o) || l.Qty > o.Qty - o.ReturnedQty)
                || r.Lines.GroupBy(l => l.OriginalLineId).Any(g => g.Count() > 1))
            {
                return PosSaleResult.Fail("pos.return_qty", "You can't return more than was sold (minus earlier returns).");
            }

            var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
            var number = await numbering.NextForTillAsync(SeriesFor(PosDocumentType.Return), today, till.Id, till.Code, ct).ConfigureAwait(false);
            var ret = new PosSale(PosDocumentType.Return, till.BranchId, till.Id, original.WarehouseId, today, clock.UtcNow.UtcDateTime, actor.UserId)
            {
                Number = number,
                CustomerId = original.CustomerId,
                ClientOrderId = r.ClientOrderId,
                OriginalSaleId = original.Id,
                Note = r.Reason.Trim(),
                ShiftId = shift?.Id,
            };
            db.Add(ret);

            var originalTaxes = await db.Set<PosSaleTax>().AsNoTracking().Where(t => t.SaleId == original.Id).ToListAsync(ct).ConfigureAwait(false);
            var lineNo = 0;
            var returnLines = new List<(PosSaleLine Line, PosSaleLine Original, decimal Fraction)>();
            foreach (var req in r.Lines)
            {
                var o = originalLines[req.OriginalLineId];
                var fraction = req.Qty / o.Qty;
                var l = new PosSaleLine(ret.Id, ++lineNo, o.ProductId, o.VariantId, o.Code, o.Description, req.Qty, o.UnitId, o.WarehouseId)
                {
                    UnitPrice = o.UnitPrice,
                    PriceIncludesTax = o.PriceIncludesTax,
                    Discount = SaleMath.Round(o.Discount * fraction),
                    Total = SaleMath.Round(o.Total * fraction),
                    TaxAmount = SaleMath.Round(o.TaxAmount * fraction),
                    OriginalLineId = o.Id,
                    OptionsJson = o.OptionsJson,
                };
                l.NetAmount = l.Total - l.TaxAmount; // shares of total and tax: the amounts always add up
                o.ReturnedQty += req.Qty;
                db.Add(l);
                returnLines.Add((l, o, fraction));
                var shares = originalTaxes.Where(t => t.LineId == o.Id).Select(t => (Tax: t, Amount: SaleMath.Round(t.TaxAmount * fraction))).ToList();
                if (shares.Count > 0)
                {
                    shares[^1] = (shares[^1].Tax, shares[^1].Amount + l.TaxAmount - shares.Sum(s => s.Amount)); // rows add up to the line tax
                }

                db.AddRange(shares.Select(s => new PosSaleTax(ret.Id, l.Id, s.Tax.TaxCodeId, s.Tax.Code, s.Tax.RatePercent, l.NetAmount, s.Amount)));
            }

            var back = await ReturnStockAsync(original, ret.Id, today, returnLines.Select(x => new ReturnStockLine(x.Original.Id, x.Line.Id, x.Fraction)).ToList(), ct)
                .ConfigureAwait(false);
            if (!back.Success)
            {
                return PosSaleResult.Fail(back.ErrorCode ?? "stock.failed", back.ErrorMessage ?? "Stock could not be returned.");
            }

            foreach (var (line, _, _) in returnLines)
            {
                line.CostAmount = back.CostByLine.GetValueOrDefault(line.Id);
            }

            ret.NetTotal = returnLines.Sum(x => x.Line.NetAmount);
            ret.TaxTotal = returnLines.Sum(x => x.Line.TaxAmount);
            ret.Total = returnLines.Sum(x => x.Line.Total);
            ret.CostTotal = returnLines.Sum(x => x.Line.CostAmount);

            if (original.DocumentType == PosDocumentType.CreditSale)
            {
                db.Add(new CustomerEntry(original.CustomerId!.Value, today, null, SourceType, ret.Id, ret.Number, 0, ret.Total));
                ErpPos.Platform.Data.Platform.CloudEvents.QueueCloudEvent(db, "sale.returned", ret.Id, clock.UtcNow.UtcDateTime); // sent to ERP SaaS (same transaction)
                return new PosSaleResult(true, null, null, ret.Id, ret.Number, ret.Total);
            }

            // Money back: as asked, or all in cash.
            var refunds = r.Refunds;
            if (refunds.Count == 0)
            {
                var cash = await db.Set<PaymentMethod>().AsNoTracking().Where(m => m.Kind == PaymentKind.Cash && m.IsActive).OrderBy(m => m.Sort).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                if (cash is null)
                {
                    return PosSaleResult.Fail("pos.payment_method", "There is no active cash payment method.");
                }

                refunds = [new PosPaymentRequest(cash.Id, ret.Total)];
            }

            if (refunds.Sum(p => p.Amount) != ret.Total)
            {
                return PosSaleResult.Fail("pos.refund_amount", $"The refund must be exactly {ret.Total:N2}.");
            }

            var ids = refunds.Select(p => p.PaymentMethodId).ToList();
            var methods = await db.Set<PaymentMethod>().AsNoTracking().Where(m => ids.Contains(m.Id) && m.IsActive && m.Kind != PaymentKind.Credit)
                .ToDictionaryAsync(m => m.Id, ct).ConfigureAwait(false);
            if (refunds.Any(p => !methods.ContainsKey(p.PaymentMethodId) || p.Amount <= 0))
            {
                return PosSaleResult.Fail("pos.payment_method", "Choose active payment methods for the refund.");
            }

            if (shift is null)
            {
                return PosSaleResult.Fail("pos.no_shift", "Open the shift on this till to give the money back.");
            }

            var money = new List<MoneyLine>();
            foreach (var p in refunds)
            {
                var method = methods[p.PaymentMethodId];
                db.Add(new PosPayment(ret.Id, p.PaymentMethodId, method.Kind, p.Amount) { Reference = p.Reference });
                if ((method.Kind == PaymentKind.Cash ? shift.AccountId : method.AccountId) is { } account)
                {
                    money.Add(new MoneyLine(account, false, (int)MoneyKindCode.PosRefund, p.Amount, p.PaymentMethodId, p.Reference));
                }
            }

            treasury.Post(new MoneyPost(SourceType, ret.Id, today, shift.Id, ret.Number, money));

            ret.Paid = ret.Total;
            ErpPos.Platform.Data.Platform.CloudEvents.QueueCloudEvent(db, "sale.returned", ret.Id, clock.UtcNow.UtcDateTime); // sent to ERP SaaS (same transaction)
            return new PosSaleResult(true, null, null, ret.Id, ret.Number, ret.Total);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Brings back stock of a sale's lines into a return / void document. A restaurant sale's stock
    /// left line by line (source <see cref="PerLineStock"/>, source id = the line id).
    /// </summary>
    private async Task<SaleStockResult> ReturnStockAsync(PosSale original, Guid returnId, DateOnly date, IReadOnlyList<ReturnStockLine> lines, CancellationToken ct)
    {
        if (original.StockSourceType != PerLineStock)
        {
            return await stock.ReturnAsync(original.StockSourceType ?? SourceType, original.StockSourceId ?? original.Id, SourceType, returnId, date, lines, ct).ConfigureAwait(false);
        }

        // Sale line id = order line id; that line owns a share of a stock line (itself, or the line it was split from).
        var ids = lines.Select(l => l.OriginalLineId).ToList();
        var shares = await db.Set<TableOrderLine>().AsNoTracking().Where(l => ids.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => (l.StockLineId, l.StockShare), ct).ConfigureAwait(false);
        var costs = new Dictionary<Guid, decimal>();
        foreach (var line in lines)
        {
            var (stockLine, share) = shares.GetValueOrDefault(line.OriginalLineId, (line.OriginalLineId, 1m));
            var r = await stock.ReturnAsync(PerLineStock, stockLine, SourceType, returnId, date,
                [new ReturnStockLine(stockLine, line.ReturnLineId, line.Fraction * share)], ct).ConfigureAwait(false);
            if (!r.Success)
            {
                return r;
            }

            foreach (var (k, v) in r.CostByLine)
            {
                costs[k] = costs.GetValueOrDefault(k) + v;
            }
        }

        return new SaleStockResult(true, null, null, costs);
    }

    // ---- reading ------------------------------------------------------------------------------

    public async Task<IReadOnlyList<PosSaleSummary>> ListAsync(DateOnly? from, DateOnly? to, Guid? tillId, string? search, CancellationToken ct = default)
    {
        var q = db.Set<PosSale>().AsNoTracking().AsQueryable();
        if (from is { } f)
        {
            q = q.Where(s => s.BusinessDate >= f);
        }

        if (to is { } t)
        {
            q = q.Where(s => s.BusinessDate <= t);
        }

        if (tillId is { } till)
        {
            q = q.Where(s => s.TillId == till);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            q = q.Where(s => s.Number.Contains(search.Trim()));
        }

        var sales = await q.OrderByDescending(s => s.SoldAtUtc).Take(500).ToListAsync(ct).ConfigureAwait(false);
        return await SummariesAsync(sales, ct).ConfigureAwait(false);
    }

    public async Task<PosSaleDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var sale = await db.Set<PosSale>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct).ConfigureAwait(false);
        if (sale is null)
        {
            return null;
        }

        var summary = (await SummariesAsync([sale], ct).ConfigureAwait(false))[0];
        var lines = await db.Set<PosSaleLine>().AsNoTracking().Where(l => l.SaleId == id).OrderBy(l => l.LineNo)
            .Select(l => new PosSaleLineDto(l.Id, l.LineNo, l.ProductId, l.VariantId, l.Code, l.Description, l.Qty, l.UnitPrice, l.Discount, l.NetAmount,
                l.TaxAmount, l.Total, l.ReturnedQty)).ToListAsync(ct).ConfigureAwait(false);
        var methods = await db.Set<PaymentMethod>().AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name, ct).ConfigureAwait(false);
        var payments = (await db.Set<PosPayment>().AsNoTracking().Where(p => p.SaleId == id).ToListAsync(ct).ConfigureAwait(false))
            .Select(p => new PosPaymentDto(p.PaymentMethodId, methods.GetValueOrDefault(p.PaymentMethodId) ?? "?", (int)p.Kind, p.Amount, p.Reference)).ToList();
        var taxes = (await db.Set<PosSaleTax>().AsNoTracking().Where(t => t.SaleId == id).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(t => (t.Code, t.RatePercent)).Select(g => new PosTaxDto(g.Key.Code, g.Key.RatePercent, g.Sum(x => x.BaseAmount), g.Sum(x => x.TaxAmount))).ToList();
        return new PosSaleDto(summary, sale.NetTotal, sale.TaxTotal, sale.CartDiscount, sale.Tip, sale.Change, sale.CreditDueDate, sale.Note, sale.VoidReason,
            lines, payments, taxes);
    }

    private async Task<List<PosSaleSummary>> SummariesAsync(IReadOnlyList<PosSale> sales, CancellationToken ct)
    {
        var customerIds = sales.Where(s => s.CustomerId != null).Select(s => s.CustomerId!.Value).Distinct().ToList();
        var names = await db.Set<Customer>().AsNoTracking().Where(c => customerIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct).ConfigureAwait(false);
        var tills = await db.Set<Till>().AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct).ConfigureAwait(false);
        return sales.Select(s => new PosSaleSummary(s.Id, s.Number, (int)s.DocumentType, (int)s.Status, s.SoldAtUtc,
            s.CustomerId is { } c ? names.GetValueOrDefault(c) : null, s.Total, s.Paid, tills.GetValueOrDefault(s.TillId) ?? "?", null, s.OriginalSaleId)).ToList();
    }

    // ---- helpers ------------------------------------------------------------------------------

    private async Task<PriceLevel?> LevelOfAsync(Guid? customerId, CancellationToken ct)
    {
        if (customerId is not { } id)
        {
            return null;
        }

        var levelId = await db.Set<Customer>().AsNoTracking().Where(c => c.Id == id).Select(c => c.PriceLevelId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return levelId is { } l ? await db.Set<PriceLevel>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == l, ct).ConfigureAwait(false) : null;
    }

    private async Task<Dictionary<Guid, TaxDto>> TaxesAsync(CancellationToken ct) =>
        (await taxDirectory.ListActiveAsync(ct).ConfigureAwait(false)).ToDictionary(t => t.Id);

    private static string Describe(Priced p) => p.Pricing.Name;
}

/// <summary>Runs a POS document in one database transaction; a concurrent conflict is retried (up to 3 times).</summary>
internal static class SalesTransaction
{
    public static async Task<PosSaleResult> RunAsync(ErpPosDbContext db, Func<Task<PosSaleResult>> work, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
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
            catch (DbUpdateException) when (attempt < 3)
            {
                db.ChangeTracker.Clear();
                if (tx is not null)
                {
                    await tx.RollbackAsync(ct).ConfigureAwait(false);
                }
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
}

/// <summary>Stock that already left with another document, per sale line (same order as the request lines).</summary>
public sealed record PrepaidStock(string SourceType, Guid SourceId, IReadOnlyList<Guid> LineIds, IReadOnlyList<decimal> Costs);
