using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Domain;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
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
        return new Work(Added<PosSale>(db), Added<PosSaleLine>(db), Added<PosSaleTax>(db), Added<PosPayment>(db), Added<CustomerEntry>(db),
            Added<MoneyMovement>(db), Added<StockMovement>(db).Where(m => m.TotalCost != 0).ToList(), voided);
    }

    private static bool WasCompleted(EntityEntry<PosSale> e) =>
        e.Property(x => x.Status).OriginalValue == PosSaleStatus.Completed;

    private sealed record Work(List<PosSale> Sales, List<PosSaleLine> Lines, List<PosSaleTax> Taxes, List<PosPayment> Payments,
        List<CustomerEntry> CustomerEntries, List<MoneyMovement> Money, List<StockMovement> Stock, List<PosSale> Voided)
    {
        public bool IsEmpty => Sales.Count + Lines.Count + Taxes.Count + Payments.Count + CustomerEntries.Count + Money.Count + Stock.Count + Voided.Count == 0;
    }

    /// <summary>One save's posting: lookups loaded once, drafts grouped per source document and date.</summary>
    private sealed class Run(DbContext db, MappingResolver map, IClock clock)
    {
        public const string PosSource = "pos_sale";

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

            NetClearing();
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

            var counterKey = m.Kind switch
            {
                MoneyKind.PosSale or MoneyKind.PosRefund or MoneyKind.PosVoid => MappingKeys.PosClearing,
                MoneyKind.CashIn or MoneyKind.CashDrop or MoneyKind.Transfer => MappingKeys.TreasuryInTransit,
                MoneyKind.Expense => MappingKeys.TreasuryDrawerExpense,
                MoneyKind.Receipt => MappingKeys.TreasuryOtherReceipts,
                MoneyKind.Payment => MappingKeys.TreasuryOtherPayments,
                MoneyKind.Opening => MappingKeys.TreasuryOpening,
                _ => amount > 0 ? MappingKeys.PosCashOver : MappingKeys.PosCashShort, // over / short, float adjustment
            };
            d.Add(new DraftLine(Map.Resolve(counterKey, (MappingScopes.Branch, branch)), -amount)
            {
                BranchId = branch, Description = m.Counterparty ?? m.Category ?? m.Note,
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
