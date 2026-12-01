using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Domain;
using ErpPos.Hrm.Domain;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.Purchases.Domain;
using ErpPos.Sales.Domain;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace ErpPos.Accounting.Infrastructure;

/// <summary>
/// The posting engine (ACCOUNTING §3.1/§3.4). On every save it turns what the save adds — POS
/// documents, stock movements, money movements, customer entries — into balanced journals saved
/// in the same transaction. Modules don't pick accounts: everything comes from the account mapping.
/// <para>
/// Each record posts against its own counter account, so every journal balances by construction.
/// The money side and the revenue side of a POS document meet in the POS clearing account
/// (<see cref="MappingKeys.PosClearing"/>); inside one journal those lines are netted away, and
/// whatever is left (a payment still missing) is visible on the mapping check, never hidden.
/// </para>
/// <para>Reads (never writes) the Sales, Inventory and Treasury records it posts from.</para>
/// </summary>
public sealed class PostingHook(IClock clock, ICurrentActor actor) : ISaveHook
{
    public int Order => 0;

    public async Task BeforeSaveAsync(DbContext context, CancellationToken cancellationToken)
    {
        if (context.Model.FindEntityType(typeof(Journal)) is null)
        {
            return; // a context without the accounting tables (one module's unit tests)
        }

        context.ChangeTracker.DetectChanges();
        var work = Collect(context);
        if (work.IsEmpty)
        {
            return;
        }

        var run = new Run(context, await MappingResolver.LoadAsync(context, cancellationToken).ConfigureAwait(false), clock);
        await run.LoadAsync(work, cancellationToken).ConfigureAwait(false);
        await run.LoadPurchasesAsync(work, cancellationToken).ConfigureAwait(false);
        await run.LoadPayrollAsync(work, cancellationToken).ConfigureAwait(false);
        run.Post(work);
        await LedgerWriter.AddAsync(context, run.Drafts(), run.Map.Accounts, clock.UtcNow.UtcDateTime, actor.UserId, cancellationToken).ConfigureAwait(false);
    }

    private static Work Collect(DbContext db)
    {
        static List<T> Added<T>(DbContext db) where T : class =>
            db.ChangeTracker.Entries<T>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();

        var voided = db.ChangeTracker.Entries<PosSale>()
            .Where(e => e.State == EntityState.Modified && e.Entity.Status == PosSaleStatus.Voided && WasCompleted(e))
            .Select(e => e.Entity).ToList();
        // Bills and supplier notes post when issued (draft → open / closed) and are reversed when voided.
        var purchases = db.ChangeTracker.Entries<PurchaseDocument>()
            .Where(e => e.State == EntityState.Modified && e.Entity.PayableSign != 0)
            .Select(e => (Doc: e.Entity, Was: e.Property(x => x.Status).OriginalValue, Now: e.Entity.Status))
            .Select(x => (x.Doc, Direction: x.Was == PurchaseDocStatus.Draft && x.Now is PurchaseDocStatus.Open or PurchaseDocStatus.Closed ? 1
                : x.Was is PurchaseDocStatus.Open or PurchaseDocStatus.Closed && x.Now == PurchaseDocStatus.Voided ? -1 : 0))
            .Where(x => x.Direction != 0).ToList();
        // Sales invoices and credit notes the same way.
        var salesDocs = db.ChangeTracker.Entries<SalesDocument>()
            .Where(e => e.State == EntityState.Modified && e.Entity.ReceivableSign != 0)
            .Select(e => (Doc: e.Entity, Was: e.Property(x => x.Status).OriginalValue, Now: e.Entity.Status))
            .Select(x => (x.Doc, Direction: x.Was == SalesDocStatus.Draft && x.Now is SalesDocStatus.Open or SalesDocStatus.Closed ? 1
                : x.Was is SalesDocStatus.Open or SalesDocStatus.Closed && x.Now == SalesDocStatus.Voided ? -1 : 0))
            .Where(x => x.Direction != 0).ToList();

        // Customer entries of sales documents and receipts are booked by their own rules (document, money); only the POS ones here.
        return new Work(Added<PosSale>(db), Added<PosSaleLine>(db), Added<PosSaleTax>(db), Added<PosPayment>(db),
            Added<CustomerEntry>(db).Where(e => e.SourceType == Run.PosSource).ToList(),
            Added<MoneyMovement>(db), Added<StockMovement>(db).Where(m => m.TotalCost != 0).ToList(), voided)
        {
            Purchases = purchases,
            SalesDocs = salesDocs,
            Settlements = Added<AdvanceSettlement>(db).Where(s => s.Expenses != 0).ToList(),
            // Payroll accrues when a run is approved and is reversed when it goes back to draft.
            Payroll = db.ChangeTracker.Entries<PayrollRun>().Where(e => e.State == EntityState.Modified && e.Property(x => x.Status).IsModified)
                .Select(e => (Run: e.Entity, Was: e.Property(x => x.Status).OriginalValue, Now: e.Entity.Status))
                .Select(x => (x.Run, Direction: x.Was == PayrollRunStatus.Draft && x.Now == PayrollRunStatus.Approved ? 1 : x.Was == PayrollRunStatus.Approved && x.Now == PayrollRunStatus.Draft ? -1 : 0))
                .Where(x => x.Direction != 0).ToList(),
            Expenses = [.. Added<Expense>(db).Select(e => (e, 1)), .. db.ChangeTracker.Entries<Expense>()
                .Where(e => e.State == EntityState.Modified && e.Entity.Status == ExpenseStatus.Voided && e.Property(x => x.Status).OriginalValue == ExpenseStatus.Posted)
                .Select(e => (e.Entity, -1))],
        };
    }

    private static bool WasCompleted(EntityEntry<PosSale> e) =>
        e.Property(x => x.Status).OriginalValue == PosSaleStatus.Completed;

    private sealed record Work(List<PosSale> Sales, List<PosSaleLine> Lines, List<PosSaleTax> Taxes, List<PosPayment> Payments,
        List<CustomerEntry> CustomerEntries, List<MoneyMovement> Money, List<StockMovement> Stock, List<PosSale> Voided)
    {
        public List<(PurchaseDocument Doc, int Direction)> Purchases { get; init; } = [];

        public List<(SalesDocument Doc, int Direction)> SalesDocs { get; init; } = [];

        public List<(Expense Expense, int Direction)> Expenses { get; init; } = [];

        public List<AdvanceSettlement> Settlements { get; init; } = [];

        public List<(PayrollRun Run, int Direction)> Payroll { get; init; } = [];

        public bool IsEmpty => Sales.Count + Lines.Count + Taxes.Count + Payments.Count + CustomerEntries.Count + Money.Count + Stock.Count + Voided.Count
            + Purchases.Count + SalesDocs.Count + Expenses.Count + Settlements.Count + Payroll.Count == 0;
    }

    /// <summary>One save's posting: lookups loaded once, drafts grouped per source document and date.</summary>
    private sealed class Run(DbContext db, MappingResolver map, IClock clock)
    {
        public const string PosSource = "pos_sale";
        public const string PurchaseSource = "pur_doc";

        private readonly Dictionary<(string, Guid, DateOnly), JournalDraft> _drafts = [];
        private Dictionary<Guid, PosSale> _sales = [];
        private Dictionary<Guid, MoneyAccount> _moneyAccounts = [];
        private Dictionary<Guid, Guid?> _warehouseBranch = [];
        private Dictionary<Guid, Guid?> _productCategory = [];
        private Dictionary<Guid, PaymentMethod> _methods = [];

        public MappingResolver Map { get; } = map;

        public async Task LoadAsync(Work w, CancellationToken ct)
        {
            var saleIds = w.Lines.Select(l => l.SaleId).Concat(w.Taxes.Select(t => t.SaleId)).Concat(w.Payments.Select(p => p.SaleId))
                .Concat(w.CustomerEntries.Where(e => e.SourceType == PosSource).Select(e => e.SourceId))
                .Concat(w.Money.Where(m => m.SourceType == PosSource).Select(m => m.SourceId))
                .Concat(w.Stock.Where(m => m.SourceType == PosSource).Select(m => m.SourceId)).ToHashSet();
            var tracked = db.ChangeTracker.Entries<PosSale>().Select(e => e.Entity).ToDictionary(s => s.Id);
            var missing = saleIds.Where(id => !tracked.ContainsKey(id)).ToList();
            if (missing.Count > 0)
            {
                foreach (var s in await db.Set<PosSale>().AsNoTracking().Where(s => missing.Contains(s.Id)).ToListAsync(ct).ConfigureAwait(false))
                {
                    tracked[s.Id] = s;
                }
            }

            _sales = tracked;

            if (w.Money.Count > 0)
            {
                var ids = w.Money.Select(m => m.AccountId).Distinct().ToList();
                _moneyAccounts = await db.Set<MoneyAccount>().AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct).ConfigureAwait(false);
                foreach (var e in db.ChangeTracker.Entries<MoneyAccount>().Where(e => e.State == EntityState.Added))
                {
                    _moneyAccounts[e.Entity.Id] = e.Entity;
                }
            }

            var productIds = w.Lines.Select(l => l.ProductId).Concat(w.Stock.Select(s => s.ProductId)).Distinct().ToList();
            if (productIds.Count > 0)
            {
                _productCategory = await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id))
                    .ToDictionaryAsync(p => p.Id, p => p.CategoryId, ct).ConfigureAwait(false);
            }

            var warehouseIds = w.Stock.Select(s => s.WarehouseId).Distinct().ToList();
            if (warehouseIds.Count > 0)
            {
                _warehouseBranch = await db.Set<Warehouse>().AsNoTracking().Where(x => warehouseIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, x => x.BranchId, ct).ConfigureAwait(false);
            }

            var voidedIds = w.Voided.Select(v => v.Id).ToList();
            var paymentRows = w.Payments.ToList();
            if (voidedIds.Count > 0)
            {
                VoidedLines = await db.Set<PosSaleLine>().AsNoTracking().Where(l => voidedIds.Contains(l.SaleId)).ToListAsync(ct).ConfigureAwait(false);
                VoidedTaxes = await db.Set<PosSaleTax>().AsNoTracking().Where(t => voidedIds.Contains(t.SaleId)).ToListAsync(ct).ConfigureAwait(false);
                VoidedPayments = await db.Set<PosPayment>().AsNoTracking().Where(p => voidedIds.Contains(p.SaleId)).ToListAsync(ct).ConfigureAwait(false);
                paymentRows.AddRange(VoidedPayments);
                productIds = VoidedLines.Select(l => l.ProductId).Where(id => !_productCategory.ContainsKey(id)).Distinct().ToList();
                foreach (var p in await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id)).Select(p => new { p.Id, p.CategoryId })
                             .ToListAsync(ct).ConfigureAwait(false))
                {
                    _productCategory[p.Id] = p.CategoryId;
                }
            }

            var methodIds = paymentRows.Select(p => p.PaymentMethodId).Distinct().ToList();
            if (methodIds.Count > 0)
            {
                _methods = await db.Set<PaymentMethod>().AsNoTracking().Where(m => methodIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct).ConfigureAwait(false);
            }
        }

        private List<PosSaleLine> VoidedLines { get; set; } = [];

        private List<PosSaleTax> VoidedTaxes { get; set; } = [];

        private List<PosPayment> VoidedPayments { get; set; } = [];

        public void Post(Work w)
        {
            foreach (var sale in w.Sales)
            {
                SaleHeader(sale, 1, sale.BusinessDate);
            }

            foreach (var line in w.Lines)
            {
                if (_sales.TryGetValue(line.SaleId, out var sale))
                {
                    Revenue(sale, line, 1, sale.BusinessDate);
                }
            }

            foreach (var tax in w.Taxes)
            {
                if (_sales.TryGetValue(tax.SaleId, out var sale))
                {
                    Vat(sale, tax, 1, sale.BusinessDate);
                }
            }

            foreach (var payment in w.Payments)
            {
                if (_sales.TryGetValue(payment.SaleId, out var sale))
                {
                    UnbankedPayment(sale, payment, 1, sale.BusinessDate);
                }
            }

            foreach (var sale in w.Voided)
            {
                // The money and stock reversals come as their own movements; here the sale's revenue side goes back.
                var date = DateOnly.FromDateTime(sale.VoidedAtUtc ?? clock.UtcNow.UtcDateTime);
                SaleHeader(sale, -1, date);
                foreach (var l in VoidedLines.Where(l => l.SaleId == sale.Id))
                {
                    Revenue(sale, l, -1, date);
                }

                foreach (var t in VoidedTaxes.Where(t => t.SaleId == sale.Id))
                {
                    Vat(sale, t, -1, date);
                }

                foreach (var p in VoidedPayments.Where(p => p.SaleId == sale.Id))
                {
                    UnbankedPayment(sale, p, -1, date);
                }

                Draft(PosSource, sale.Id, date, JournalKind.Pos, sale).Description = "POS void " + sale.Number;
            }

            foreach (var e in w.CustomerEntries)
            {
                CustomerEntry(e);
            }

            var pairs = PairedMoves(w.Money);
            foreach (var m in w.Money)
            {
                Money(m, pairs.Contains(m.Id));
            }

            foreach (var s in w.Stock)
            {
                Stock(s);
            }

            foreach (var (doc, direction) in w.Purchases)
            {
                Purchase(doc, direction);
            }

            foreach (var (doc, direction) in w.SalesDocs)
            {
                SalesDoc(doc, direction);
            }

            foreach (var (expense, direction) in w.Expenses)
            {
                ExpenseRule(expense, direction);
            }

            // Expenses justified against a staff advance: the advance goes down, the expense is booked.
            foreach (var s in w.Settlements)
            {
                var d = Draft("staff_advance", s.AdvanceId, s.Date, JournalKind.Treasury, null);
                d.Description = "Advance settled";
                d.Pair(Map.Resolve(MappingKeys.TreasuryOtherPayments), Map.Resolve(MappingKeys.TreasuryStaffAdvance), s.Expenses,
                    new DraftLine(Guid.Empty, 0) { Description = s.Note });
            }

            foreach (var (payrollRun, direction) in w.Payroll)
            {
                PayrollRule(payrollRun, direction);
            }

            NetClearing();
        }

        // ---- payroll ---------------------------------------------------------------------------

        public const string PayrollSource = "hrm_payroll";
        private List<Payslip> _payslips = [];

        public async Task LoadPayrollAsync(Work w, CancellationToken ct)
        {
            if (w.Payroll.Count == 0)
            {
                return;
            }

            var ids = w.Payroll.Select(p => p.Run.Id).ToList();
            _payslips = await db.Set<Payslip>().AsNoTracking().Where(p => ids.Contains(p.RunId)).ToListAsync(ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Accrual of a month's payroll, dated the month end: Dr salaries (gross) and social charges (company INSS and IRPS it takes on),
        /// Cr INSS and IRPS payable, net salaries payable, staff loans and other deductions. Salary costs carry the employee's cost centre.
        /// Going back to draft posts the same with the signs turned.
        /// </summary>
        private void PayrollRule(PayrollRun run, int direction)
        {
            var date = run.Period.AddMonths(1).AddDays(-1);
            var d = Draft(PayrollSource, run.Id, date, JournalKind.General, null);
            (d.Description, d.Reference) = (direction > 0 ? "Payroll " + run.Period.ToString("MM/yyyy", System.Globalization.CultureInfo.InvariantCulture)
                : "Payroll reopened " + run.Period.ToString("MM/yyyy", System.Globalization.CultureInfo.InvariantCulture), run.Number);
            foreach (var s in _payslips.Where(p => p.RunId == run.Id))
            {
                var branch = s.BranchId == Guid.Empty ? (Guid?)null : s.BranchId;
                var line = new DraftLine(Guid.Empty, 0) { BranchId = branch, SourceLineId = s.Id };
                var cost = line with { CostCentreId = s.CostCentreId };
                d.Add(cost with { AccountId = Map.Resolve(MappingKeys.PayrollSalaries, (MappingScopes.Branch, branch)), Amount = direction * s.Gross });
                d.Add(cost with { AccountId = Map.Resolve(MappingKeys.PayrollSocialCharges, (MappingScopes.Branch, branch)), Amount = direction * (s.InssEmployer + s.CompanyCovered) });
                d.Add(line with { AccountId = Map.Resolve(MappingKeys.PayrollInss), Amount = -direction * (s.InssEmployee + s.InssEmployer) });
                d.Add(line with { AccountId = Map.Resolve(MappingKeys.PayrollIrps), Amount = -direction * (s.Irps + s.CompanyCovered) });
                d.Add(line with { AccountId = Map.Resolve(MappingKeys.PayrollNetPayable), Amount = -direction * s.Net });
                d.Add(line with { AccountId = Map.Resolve(MappingKeys.PayrollLoans), Amount = -direction * s.Loans });
                d.Add(line with { AccountId = Map.Resolve(MappingKeys.PayrollDeductions), Amount = -direction * s.Deductions });
                // A payslip floored at zero net (deductions above pay): the part not taken stays owed by the employee on salaries payable.
                var rest = s.Gross - s.Loans - s.Deductions - s.InssEmployee - s.Irps - s.Net;
                if (rest != 0)
                {
                    d.Add(line with { AccountId = Map.Resolve(MappingKeys.PayrollNetPayable), Amount = -direction * rest });
                }
            }
        }

        // ---- purchases -------------------------------------------------------------------------

        private List<PurchaseLine> _purchaseLines = [];
        private List<PurchaseTax> _purchaseTaxes = [];
        private Dictionary<Guid, (decimal Qty, decimal Net, PurchaseDocType Type)> _purchaseSources = [];
        private Dictionary<Guid, Guid> _paymentVendor = [];
        private List<SalesDocLine> _salesLines = [];
        private List<SalesDocTax> _salesTaxes = [];
        private Dictionary<Guid, Guid> _receiptCustomer = [];

        public const string SalesDocSource = "sal_doc";
        public const string ExpenseSource = "pur_expense";

        /// <summary>
        /// A direct expense: Dr the category's expense account, Dr VAT input; Cr the supplier's payable
        /// when not paid now (when paid, the money movement in the same journal is the credit). Void reverses.
        /// </summary>
        private void ExpenseRule(Expense e, int direction)
        {
            var date = direction > 0 ? e.Date : DateOnly.FromDateTime(e.VoidedAtUtc ?? clock.UtcNow.UtcDateTime);
            var d = Draft(ExpenseSource, e.Id, date, JournalKind.Purchase, null);
            (d.Kind, d.Description, d.Reference) = (JournalKind.Purchase, (direction > 0 ? "Expense: " : "Expense voided: ") + e.Description, e.Number);
            d.Add(new DraftLine(Map.Resolve(MappingKeys.ExpensesExpense, (MappingScopes.ExpenseCategory, e.CategoryId), (MappingScopes.Branch, e.BranchId)),
                e.NetAmount * direction) { BranchId = e.BranchId, Description = e.Description, SourceLineId = e.Id });
            if (e.TaxCodeId is { } tax && e.TaxAmount != 0)
            {
                d.Add(new DraftLine(Map.Resolve(MappingKeys.PurchasesVatInput, (MappingScopes.TaxCode, tax)), e.TaxAmount * direction)
                {
                    BranchId = e.BranchId, TaxCodeId = tax, TaxBase = e.NetAmount * direction, Description = e.Description,
                });
            }

            if (e.PaidFromAccountId is null)
            {
                d.Add(new DraftLine(Map.Resolve(MappingKeys.PurchasesPayable, (MappingScopes.Branch, e.BranchId)), -e.Total * direction)
                {
                    BranchId = e.BranchId, PartyType = PartyType.Vendor, PartyId = e.VendorId,
                });
            }
        }

        /// <summary>
        /// A sales invoice issued: Dr the customer's receivable, Cr revenue per line (by product /
        /// category / branch), Cr VAT output per tax code with its base. A credit note the other way;
        /// a void reverses. Cost of goods comes with the stock movements (same journal when same day).
        /// </summary>
        private void SalesDoc(SalesDocument doc, int direction)
        {
            var sign = doc.ReceivableSign * direction;
            var date = direction > 0 ? doc.Date : DateOnly.FromDateTime(doc.VoidedAtUtc ?? clock.UtcNow.UtcDateTime);
            var d = Draft(SalesDocSource, doc.Id, date, JournalKind.General, null);
            d.Kind = JournalKind.General;
            d.Description = (doc.Type == SalesDocType.CreditNote ? "Credit note" : "Sales invoice") + (direction < 0 ? " (voided)" : string.Empty);
            d.Reference = doc.Number;
            d.BranchId ??= doc.BranchId;
            d.Add(new DraftLine(Map.Resolve(MappingKeys.SalesReceivable, (MappingScopes.Branch, doc.BranchId)), doc.Total * sign)
            {
                BranchId = doc.BranchId, PartyType = PartyType.Customer, PartyId = doc.CustomerId,
            });
            foreach (var l in _salesLines.Where(l => l.DocumentId == doc.Id))
            {
                var revenue = Map.Resolve(MappingKeys.SalesRevenue, (MappingScopes.Product, l.ProductId),
                    (MappingScopes.Category, l.ProductId is { } p ? _productCategory.GetValueOrDefault(p) : null), (MappingScopes.Branch, doc.BranchId));
                d.Add(new DraftLine(revenue, -l.NetAmount * sign) { BranchId = doc.BranchId, ProductId = l.ProductId, Description = l.Description, SourceLineId = l.Id });
            }

            foreach (var t in _salesTaxes.Where(t => t.DocumentId == doc.Id))
            {
                d.Add(new DraftLine(Map.Resolve(MappingKeys.SalesVatOutput, (MappingScopes.TaxCode, t.TaxCodeId)), -t.TaxAmount * sign)
                {
                    BranchId = doc.BranchId, TaxCodeId = t.TaxCodeId, TaxBase = -t.BaseAmount * sign, Description = t.Code, SourceLineId = t.Id,
                });
            }
        }

        public async Task LoadPurchasesAsync(Work w, CancellationToken ct)
        {
            if (w.Purchases.Count > 0)
            {
                var ids = w.Purchases.Select(p => p.Doc.Id).ToList();
                _purchaseLines = await db.Set<PurchaseLine>().AsNoTracking().Where(l => ids.Contains(l.DocumentId)).ToListAsync(ct).ConfigureAwait(false);
                _purchaseTaxes = await db.Set<PurchaseTax>().AsNoTracking().Where(t => ids.Contains(t.DocumentId)).ToListAsync(ct).ConfigureAwait(false);
                var sourceIds = _purchaseLines.Where(l => l.SourceLineId is not null).Select(l => l.SourceLineId!.Value).Distinct().ToList();
                _purchaseSources = (await (from l in db.Set<PurchaseLine>().AsNoTracking()
                                           join d in db.Set<PurchaseDocument>().AsNoTracking() on l.DocumentId equals d.Id
                                           where sourceIds.Contains(l.Id)
                                           select new { l.Id, l.Qty, l.NetAmount, d.Type }).ToListAsync(ct).ConfigureAwait(false))
                    .ToDictionary(x => x.Id, x => (x.Qty, x.NetAmount, x.Type));
                var productIds = _purchaseLines.Where(l => l.ProductId is not null && !_productCategory.ContainsKey(l.ProductId!.Value)).Select(l => l.ProductId!.Value).Distinct().ToList();
                foreach (var p in await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id)).Select(p => new { p.Id, p.CategoryId }).ToListAsync(ct).ConfigureAwait(false))
                {
                    _productCategory[p.Id] = p.CategoryId;
                }
            }

            if (w.SalesDocs.Count > 0)
            {
                var ids = w.SalesDocs.Select(p => p.Doc.Id).ToList();
                _salesLines = await db.Set<SalesDocLine>().AsNoTracking().Where(l => ids.Contains(l.DocumentId)).ToListAsync(ct).ConfigureAwait(false);
                _salesTaxes = await db.Set<SalesDocTax>().AsNoTracking().Where(t => ids.Contains(t.DocumentId)).ToListAsync(ct).ConfigureAwait(false);
                var productIds = _salesLines.Where(l => l.ProductId is not null && !_productCategory.ContainsKey(l.ProductId!.Value)).Select(l => l.ProductId!.Value).Distinct().ToList();
                foreach (var p in await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id)).Select(p => new { p.Id, p.CategoryId }).ToListAsync(ct).ConfigureAwait(false))
                {
                    _productCategory[p.Id] = p.CategoryId;
                }
            }

            var receiptIds = w.Money.Where(m => m.Kind == MoneyKind.CustomerReceipt).Select(m => m.SourceId).Distinct().ToList();
            if (receiptIds.Count > 0)
            {
                _receiptCustomer = db.ChangeTracker.Entries<CustomerReceipt>().Where(e => receiptIds.Contains(e.Entity.Id)).ToDictionary(e => e.Entity.Id, e => e.Entity.CustomerId);
                var missingReceipts = receiptIds.Where(id => !_receiptCustomer.ContainsKey(id)).ToList();
                foreach (var r in await db.Set<CustomerReceipt>().AsNoTracking().Where(r => missingReceipts.Contains(r.Id)).Select(r => new { r.Id, r.CustomerId })
                             .ToListAsync(ct).ConfigureAwait(false))
                {
                    _receiptCustomer[r.Id] = r.CustomerId;
                }
            }

            var paymentIds = w.Money.Where(m => m.Kind == MoneyKind.SupplierPayment).Select(m => m.SourceId).Distinct().ToList();
            if (paymentIds.Count > 0)
            {
                _paymentVendor = db.ChangeTracker.Entries<SupplierPayment>().Where(e => paymentIds.Contains(e.Entity.Id)).ToDictionary(e => e.Entity.Id, e => e.Entity.VendorId);
                var missing = paymentIds.Where(id => !_paymentVendor.ContainsKey(id)).ToList();
                foreach (var p in await db.Set<SupplierPayment>().AsNoTracking().Where(p => missing.Contains(p.Id)).Select(p => new { p.Id, p.VendorId })
                             .ToListAsync(ct).ConfigureAwait(false))
                {
                    _paymentVendor[p.Id] = p.VendorId;
                }
            }
        }

        /// <summary>
        /// A bill (or debit note) issued: Dr goods received not invoiced for stock lines (the price
        /// difference to what was received goes to the price variance), Dr expense for other lines,
        /// Dr VAT input per tax code; Cr the supplier's payable. A credit note the other way; a void reverses.
        /// </summary>
        private void Purchase(PurchaseDocument doc, int direction)
        {
            var sign = doc.PayableSign * direction;
            var date = direction > 0 ? doc.Date : DateOnly.FromDateTime(doc.VoidedAtUtc ?? clock.UtcNow.UtcDateTime);
            var d = Draft(PurchaseSource, doc.Id, date, JournalKind.Purchase, null);
            d.Description = doc.Type switch
            {
                PurchaseDocType.BillCredit => "Supplier credit note",
                PurchaseDocType.DebitNote => "Supplier debit note",
                _ => "Supplier bill",
            } + (direction < 0 ? " (voided)" : string.Empty);
            d.Reference = doc.SupplierReference is { } supplierRef ? $"{doc.Number} · {supplierRef}" : doc.Number;
            foreach (var l in _purchaseLines.Where(l => l.DocumentId == doc.Id))
            {
                (string, Guid?)[] scopes = [(MappingScopes.Product, l.ProductId), (MappingScopes.Category, l.ProductId is { } p ? _productCategory.GetValueOrDefault(p) : null),
                    (MappingScopes.Branch, doc.BranchId)];
                var template = new DraftLine(Guid.Empty, 0) { BranchId = doc.BranchId, ProductId = l.ProductId, Description = l.Description, SourceLineId = l.Id };
                if (l.IsStock)
                {
                    // What was received for this line (at its receiving cost) clears goods received not invoiced.
                    var received = l.SourceLineId is { } s && _purchaseSources.TryGetValue(s, out var src) && src.Type == PurchaseDocType.GoodsReceived && src.Qty != 0
                        ? Math.Round(src.Net * l.Qty / src.Qty, 2, MidpointRounding.AwayFromZero)
                        : l.NetAmount;
                    d.Add(template with { AccountId = Map.Resolve(MappingKeys.InventoryReceiptClearing, (MappingScopes.Branch, doc.BranchId)), Amount = received * sign });
                    d.Add(template with { AccountId = Map.Resolve(MappingKeys.PurchasesPriceVariance, scopes), Amount = (l.NetAmount - received) * sign });
                }
                else
                {
                    d.Add(template with { AccountId = Map.Resolve(MappingKeys.PurchasesExpense, scopes), Amount = l.NetAmount * sign });
                }
            }

            foreach (var t in _purchaseTaxes.Where(t => t.DocumentId == doc.Id))
            {
                var line = _purchaseLines.FirstOrDefault(l => l.Id == t.LineId);
                d.Add(new DraftLine(Map.Resolve(MappingKeys.PurchasesVatInput, (MappingScopes.TaxCode, t.TaxCodeId)), t.TaxAmount * sign)
                {
                    BranchId = doc.BranchId, TaxCodeId = t.TaxCodeId, TaxBase = t.BaseAmount * sign, ProductId = line?.ProductId, Description = t.Code, SourceLineId = t.Id,
                });
            }

            d.Add(new DraftLine(Map.Resolve(MappingKeys.PurchasesPayable, (MappingScopes.Branch, doc.BranchId)), -doc.Total * sign)
            {
                BranchId = doc.BranchId, PartyType = PartyType.Vendor, PartyId = doc.VendorId,
            });
        }

        public List<JournalDraft> Drafts() => _drafts.Values.ToList();

        // ---- sales -----------------------------------------------------------------------------

        /// <summary>+1 for a sale, −1 for a return; × −1 again when a document is voided.</summary>
        private static int Sign(PosSale sale) => sale.DocumentType == PosDocumentType.Return ? -1 : 1;

        private Guid Clearing(Guid branch) => Map.Resolve(MappingKeys.PosClearing, (MappingScopes.Branch, branch));

        private void SaleHeader(PosSale sale, int direction, DateOnly date)
        {
            var d = Draft(PosSource, sale.Id, date, JournalKind.Pos, sale);
            var tip = sale.Tip * Sign(sale) * direction;
            if (tip != 0)
            {
                d.Pair(Clearing(sale.BranchId), Map.Resolve(MappingKeys.PosTips, (MappingScopes.Branch, sale.BranchId)), tip,
                    new DraftLine(Guid.Empty, 0) { BranchId = sale.BranchId, Description = "Tip" });
            }
        }

        private void Revenue(PosSale sale, PosSaleLine line, int direction, DateOnly date)
        {
            if (sale.DocumentType == PosDocumentType.Internal)
            {
                return; // valued at cost, no revenue: the stock movement posts the internal-use expense
            }

            var amount = line.NetAmount * Sign(sale) * direction;
            var revenue = Map.Resolve(MappingKeys.SalesRevenue, (MappingScopes.Product, line.ProductId),
                (MappingScopes.Category, _productCategory.GetValueOrDefault(line.ProductId)), (MappingScopes.Branch, sale.BranchId));
            Draft(PosSource, sale.Id, date, JournalKind.Pos, sale).Pair(Clearing(sale.BranchId), revenue, amount,
                new DraftLine(Guid.Empty, 0) { BranchId = sale.BranchId, ProductId = line.ProductId, Description = line.Description, SourceLineId = line.Id });
        }

        private void Vat(PosSale sale, PosSaleTax tax, int direction, DateOnly date)
        {
            if (sale.DocumentType == PosDocumentType.Internal)
            {
                return;
            }

            var sign = Sign(sale) * direction;
            var d = Draft(PosSource, sale.Id, date, JournalKind.Pos, sale);
            d.Add(new DraftLine(Clearing(sale.BranchId), tax.TaxAmount * sign) { BranchId = sale.BranchId });
            d.Add(new DraftLine(Map.Resolve(MappingKeys.SalesVatOutput, (MappingScopes.TaxCode, tax.TaxCodeId)), -tax.TaxAmount * sign)
            {
                BranchId = sale.BranchId, TaxCodeId = tax.TaxCodeId, TaxBase = -tax.BaseAmount * sign, Description = tax.Code, SourceLineId = tax.Id,
            });
        }

        /// <summary>A card / mobile / transfer payment whose method has no money account: it waits in the payment clearing account.</summary>
        private void UnbankedPayment(PosSale sale, PosPayment p, int direction, DateOnly date)
        {
            if (p.Kind is PaymentKind.Cash or PaymentKind.Credit || !_methods.TryGetValue(p.PaymentMethodId, out var method) || method.AccountId is not null)
            {
                return;
            }

            var amount = p.Amount * Sign(sale) * direction;
            Draft(PosSource, sale.Id, date, JournalKind.Pos, sale).Pair(
                Map.Resolve(MappingKeys.PosPaymentClearing, (MappingScopes.PaymentMethod, p.PaymentMethodId)), Clearing(sale.BranchId), amount,
                new DraftLine(Guid.Empty, 0) { BranchId = sale.BranchId, Description = method.Name, SourceLineId = p.Id });
        }

        private void CustomerEntry(CustomerEntry e)
        {
            var sale = e.SourceType == PosSource ? _sales.GetValueOrDefault(e.SourceId) : null;
            var branch = sale?.BranchId;
            var amount = e.Debit - e.Credit;
            var d = Draft(e.SourceType, e.SourceId, e.Date, sale is null ? JournalKind.General : JournalKind.Pos, sale);
            d.Reference ??= e.Number;
            d.Add(new DraftLine(Map.Resolve(MappingKeys.SalesReceivable, (MappingScopes.Branch, branch)), amount)
            {
                BranchId = branch, PartyType = PartyType.Customer, PartyId = e.CustomerId, SourceLineId = e.Id,
            });
            d.Add(new DraftLine(branch is { } b ? Clearing(b) : Map.Resolve(MappingKeys.PosClearing), -amount) { BranchId = branch });
        }

        // ---- money -----------------------------------------------------------------------------

        /// <summary>Cash in from / drop into another account: two movements of one move, no counter account needed.</summary>
        private static HashSet<Guid> PairedMoves(List<MoneyMovement> moves)
        {
            var paired = new HashSet<Guid>();
            foreach (var m in moves.Where(m => m.TransferId is not null))
            {
                paired.Add(m.Id);
            }

            foreach (var m in moves.Where(m => m.Kind is MoneyKind.CashIn or MoneyKind.CashDrop && !paired.Contains(m.Id)))
            {
                var other = moves.FirstOrDefault(o => o.Id != m.Id && !paired.Contains(o.Id) && o.Kind == m.Kind && o.Amount == m.Amount
                    && o.SourceType == m.SourceType && o.SourceId == m.SourceId && o.Direction != m.Direction && o.AccountId != m.AccountId);
                if (other is not null)
                {
                    paired.Add(m.Id);
                    paired.Add(other.Id);
                }
            }

            return paired;
        }

        private void Money(MoneyMovement m, bool paired)
        {
            var account = _moneyAccounts.GetValueOrDefault(m.AccountId);
            var branch = account?.BranchId;
            var key = account?.Kind switch
            {
                MoneyAccountKind.Drawer => MappingKeys.TreasuryDrawer,
                MoneyAccountKind.Bank => MappingKeys.TreasuryBank,
                MoneyAccountKind.MobileMoney => MappingKeys.TreasuryMobile,
                _ => MappingKeys.TreasuryCash,
            };
            var ledger = Map.Resolve(key, (MappingScopes.MoneyAccount, m.AccountId), (MappingScopes.Branch, branch));
            var sale = m.SourceType == PosSource ? _sales.GetValueOrDefault(m.SourceId) : null;
            branch ??= sale?.BranchId;
            var d = Draft(m.SourceType, m.SourceId, m.BusinessDate, sale is not null ? JournalKind.Pos : JournalKind.Treasury, sale);
            d.Reference ??= m.Number;
            var amount = m.SignedAmount;
            var text = account?.Name;
            d.Add(new DraftLine(ledger, amount) { BranchId = branch, Description = text, SourceLineId = m.Id });
            if (paired)
            {
                return;
            }

            if (m.SourceType == ExpenseSource)
            {
                return; // the expense rule books the other side (expense, VAT) in the same journal
            }

            if (m.Kind == MoneyKind.CustomerReceipt)
            {
                // Received from (or given back to) a customer: their receivable goes down (or up again).
                d.Kind = JournalKind.General;
                d.Description = amount > 0 ? "Customer receipt" : "Customer receipt voided";
                d.Add(new DraftLine(Map.Resolve(MappingKeys.SalesReceivable, (MappingScopes.Branch, branch)), -amount)
                {
                    BranchId = branch, PartyType = PartyType.Customer, PartyId = _receiptCustomer.TryGetValue(m.SourceId, out var c) ? c : null,
                    Description = m.Reference,
                });
                return;
            }

            if (m.Kind == MoneyKind.SupplierPayment)
            {
                // Paid to (or back from) a supplier: their payable goes down (or up again).
                d.Kind = JournalKind.Purchase;
                d.Description = amount < 0 ? "Supplier payment" : "Supplier payment voided";
                d.Add(new DraftLine(Map.Resolve(MappingKeys.PurchasesPayable, (MappingScopes.Branch, branch)), -amount)
                {
                    BranchId = branch, PartyType = PartyType.Vendor, PartyId = _paymentVendor.TryGetValue(m.SourceId, out var v) ? v : null,
                    Description = m.Reference,
                });
                return;
            }

            var counterKey = m.Kind switch
            {
                MoneyKind.PosSale or MoneyKind.PosRefund or MoneyKind.PosVoid => MappingKeys.PosClearing,
                MoneyKind.CashIn or MoneyKind.CashDrop or MoneyKind.Transfer => MappingKeys.TreasuryInTransit,
                MoneyKind.Expense => MappingKeys.TreasuryDrawerExpense,
                MoneyKind.Receipt => MappingKeys.TreasuryOtherReceipts,
                MoneyKind.Payment => MappingKeys.TreasuryOtherPayments,
                MoneyKind.Opening => MappingKeys.TreasuryOpening,
                MoneyKind.StaffAdvance or MoneyKind.AdvanceReturn => MappingKeys.TreasuryStaffAdvance,
                MoneyKind.PayrollPayment => MappingKeys.PayrollNetPayable,
                MoneyKind.IrpsPayment => MappingKeys.PayrollIrps,
                MoneyKind.InssPayment => MappingKeys.PayrollInss,
                _ => amount > 0 ? MappingKeys.PosCashOver : MappingKeys.PosCashShort, // over / short, float adjustment
            };
            d.Add(new DraftLine(Map.Resolve(counterKey, (MappingScopes.Branch, branch)), -amount)
            {
                BranchId = branch, CostCentreId = m.CostCentreId, Description = m.Counterparty ?? m.Category ?? m.Note,
            });
        }

        // ---- stock -----------------------------------------------------------------------------

        private void Stock(StockMovement s)
        {
            var branch = _warehouseBranch.GetValueOrDefault(s.WarehouseId);
            var category = _productCategory.GetValueOrDefault(s.ProductId);
            (string, Guid?)[] scopes =
            [
                (MappingScopes.Product, s.ProductId), (MappingScopes.Category, category), (MappingScopes.Warehouse, s.WarehouseId), (MappingScopes.Branch, branch),
            ];
            var counterKey = s.MovementType switch
            {
                MovementType.Opening => MappingKeys.InventoryOpening,
                MovementType.Receipt or MovementType.PurchaseReceipt or MovementType.PurchaseReturn => MappingKeys.InventoryReceiptClearing,
                MovementType.Sale or MovementType.SaleReturn or MovementType.PosSale or MovementType.PosVoid => MappingKeys.InventoryCogs,
                MovementType.TransferOut or MovementType.TransferIn => MappingKeys.InventoryInTransit,
                MovementType.AdjustmentIn => MappingKeys.InventoryCountGain,
                MovementType.AdjustmentOut => MappingKeys.InventoryCountLoss,
                MovementType.CountAdjustment => s.TotalCost > 0 ? MappingKeys.InventoryCountGain : MappingKeys.InventoryCountLoss,
                MovementType.Loss or MovementType.KitchenLoss => MappingKeys.InventoryLoss,
                MovementType.InternalConsumption => MappingKeys.InventoryInternalUse,
                _ => MappingKeys.InventoryProduction,
            };
            var sale = s.SourceType == PosSource ? _sales.GetValueOrDefault(s.SourceId) : null;
            var d = Draft(s.SourceType, s.SourceId, s.BusinessDate, sale is not null ? JournalKind.Pos : JournalKind.Stock, sale);
            d.Reference ??= s.Note;
            var template = new DraftLine(Guid.Empty, 0) { BranchId = branch, ProductId = s.ProductId, SourceLineId = s.Id };
            d.Pair(Map.Resolve(MappingKeys.InventoryAsset, scopes), Map.Resolve(counterKey, scopes), s.TotalCost, template);
        }

        // ---- drafts ----------------------------------------------------------------------------

        private JournalDraft Draft(string sourceType, Guid sourceId, DateOnly date, JournalKind kind, PosSale? sale)
        {
            if (!_drafts.TryGetValue((sourceType, sourceId, date), out var d))
            {
                d = new JournalDraft(kind, date, Describe(sourceType, sale), sourceType, sourceId) { BranchId = sale?.BranchId, Reference = sale?.Number };
                _drafts[(sourceType, sourceId, date)] = d;
            }

            return d;
        }

        private static string Describe(string sourceType, PosSale? sale) => sourceType switch
        {
            PosSource when sale is not null => sale.DocumentType switch
            {
                PosDocumentType.CreditSale => "POS credit sale",
                PosDocumentType.Internal => "POS internal consumption",
                PosDocumentType.Return => "POS return",
                _ => "POS sale",
            },
            "stock_receipt" => "Stock receipt",
            "stock_adjustment" => "Stock adjustment",
            "stock_transfer" => "Stock transfer",
            "stock_count" => "Stock count",
            "rest_line" => "Restaurant order line",
            "rest_void" => "Restaurant void",
            "cash_session" => "Till shift",
            "cash_receipt" => "Receipt",
            "cash_payment" => "Payment",
            "cash_transfer" => "Transfer",
            _ => sourceType,
        };

        /// <summary>Inside one journal, lines on the POS clearing account cancel out; only a real difference stays.</summary>
        private void NetClearing()
        {
            var clearing = Map.AccountsFor(MappingKeys.PosClearing);
            foreach (var d in _drafts.Values)
            {
                var groups = d.Lines.Where(l => clearing.Contains(l.AccountId)).GroupBy(l => (l.AccountId, l.BranchId)).ToList();
                if (groups.Count == 0)
                {
                    continue;
                }

                d.Lines.RemoveAll(l => clearing.Contains(l.AccountId));
                foreach (var g in groups)
                {
                    d.Add(new DraftLine(g.Key.AccountId, g.Sum(l => l.Amount)) { BranchId = g.Key.BranchId });
                }
            }
        }
    }
}
