using System.Globalization;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.Platform.Data.Platform;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>Stock rules (min / max / reorder), the low-stock list and the zone source warehouses.</summary>
public sealed class StockRuleService(ErpPosDbContext db)
{
    // ---- rules ---------------------------------------------------------------------------------

    public async Task<IReadOnlyList<StockRuleDto>> GetAsync(Guid productId, CancellationToken ct = default) =>
        (await db.Set<StockRule>().AsNoTracking().Where(r => r.ProductId == productId && !r.IsDeleted).ToListAsync(ct).ConfigureAwait(false))
        .Select(r => new StockRuleDto(NullIfEmpty(r.VariantId), NullIfEmpty(r.WarehouseId), r.MinQty, r.MaxQty, r.ReorderQty)).ToList();

    /// <summary>Replaces the product's rules. One rule per variant + warehouse combination.</summary>
    public async Task<InventoryResult> SaveAsync(Guid productId, SaveStockRulesRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (!await db.Set<Product>().AnyAsync(p => p.Id == productId && !p.IsDeleted, ct).ConfigureAwait(false))
        {
            return InventoryResult.Fail("product.not_found", "Product not found.");
        }

        if (r.Rules.Any(x => x.MinQty < 0 || x.MaxQty < 0 || x.ReorderQty <= 0 || (x.MaxQty is { } max && max < x.MinQty)))
        {
            return InventoryResult.Fail("rule.qty", "Quantities can't be negative, and the maximum can't be below the minimum.");
        }

        if (r.Rules.GroupBy(x => (x.VariantId, x.WarehouseId)).Any(g => g.Count() > 1))
        {
            return InventoryResult.Fail("rule.duplicate", "There are two rules for the same warehouse and variant.");
        }

        var variantIds = r.Rules.Where(x => x.VariantId is not null).Select(x => x.VariantId!.Value).Distinct().ToList();
        if (variantIds.Count > 0 && await db.Set<Variant>().CountAsync(v => v.ProductId == productId && variantIds.Contains(v.Id), ct).ConfigureAwait(false) != variantIds.Count)
        {
            return InventoryResult.Fail("rule.variant", "A variant doesn't belong to this product.");
        }

        var old = await db.Set<StockRule>().Where(x => x.ProductId == productId && !x.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
        db.RemoveRange(old);
        foreach (var x in r.Rules)
        {
            db.Add(new StockRule(productId, x.VariantId ?? Guid.Empty, x.WarehouseId ?? Guid.Empty) { MinQty = x.MinQty, MaxQty = x.MaxQty, ReorderQty = x.ReorderQty });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(productId);
    }

    /// <summary>
    /// The rule that applies to a product / variant in a warehouse: a warehouse rule beats an
    /// all-warehouses rule, then a variant rule beats a whole-product rule.
    /// </summary>
    public static StockRule? Effective(IEnumerable<StockRule> productRules, Guid warehouseId, Guid variantId) =>
        productRules
            .Where(r => (r.WarehouseId == warehouseId || r.WarehouseId == Guid.Empty) && (r.VariantId == variantId || r.VariantId == Guid.Empty))
            .OrderByDescending(r => (r.WarehouseId == warehouseId ? 2 : 0) + (r.VariantId == variantId && variantId != Guid.Empty ? 1 : 0))
            .FirstOrDefault();

    // ---- low stock -----------------------------------------------------------------------------

    /// <summary>
    /// Products below their minimum in the given warehouses. A rule for one warehouse always counts
    /// (even with no stock at all); a rule for every warehouse only where the product has been stocked.
    /// </summary>
    public async Task<IReadOnlyList<LowStockRow>> LowStockAsync(IReadOnlyCollection<Guid> warehouses, CancellationToken ct = default)
    {
        var rules = await db.Set<StockRule>().AsNoTracking().Where(r => !r.IsDeleted && r.MinQty > 0).ToListAsync(ct).ConfigureAwait(false);
        if (rules.Count == 0 || warehouses.Count == 0)
        {
            return [];
        }

        var productIds = rules.Select(r => r.ProductId).Distinct().ToList();
        var stock = await db.Set<StockBalance>().AsNoTracking()
            .Where(b => warehouses.Contains(b.WarehouseId) && productIds.Contains(b.ProductId))
            .GroupBy(b => new { b.WarehouseId, b.ProductId, b.VariantId })
            .Select(g => new { g.Key.WarehouseId, g.Key.ProductId, g.Key.VariantId, Qty = g.Sum(b => b.QtyOnHand) })
            .ToListAsync(ct).ConfigureAwait(false);
        var keys = stock.ToDictionary(s => (s.WarehouseId, s.ProductId, s.VariantId), s => s.Qty);

        // Warehouse rules count even without any stock row (nothing ever received = 0 on hand).
        foreach (var r in rules.Where(r => r.WarehouseId != Guid.Empty && warehouses.Contains(r.WarehouseId)))
        {
            keys.TryAdd((r.WarehouseId, r.ProductId, r.VariantId), 0);
        }

        var products = await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id) && !p.IsDeleted && p.IsActive)
            .ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        var variants = await db.Set<Variant>().AsNoTracking().Where(v => productIds.Contains(v.ProductId)).ToDictionaryAsync(v => v.Id, ct).ConfigureAwait(false);
        var units = await db.Set<Unit>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Symbol, ct).ConfigureAwait(false);
        var names = await db.Set<Warehouse>().AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Name, ct).ConfigureAwait(false);
        var byProduct = rules.ToLookup(r => r.ProductId);

        var rows = new List<LowStockRow>();
        foreach (var ((warehouseId, productId, variantId), qty) in keys)
        {
            if (!products.TryGetValue(productId, out var p)
                || (variantId != Guid.Empty && !(variants.GetValueOrDefault(variantId)?.IsActive ?? false))
                || Effective(byProduct[productId], warehouseId, variantId) is not { } rule
                || qty >= rule.MinQty)
            {
                continue;
            }

            rows.Add(new LowStockRow(warehouseId, names.GetValueOrDefault(warehouseId) ?? "?", productId, p.Code, p.Name, NullIfEmpty(variantId),
                variants.GetValueOrDefault(variantId)?.Label, units.GetValueOrDefault(p.BaseUnitId) ?? "?", qty, rule.MinQty, rule.MaxQty, Suggested(rule, qty)));
        }

        return rows.OrderBy(r => r.Warehouse, StringComparer.CurrentCulture).ThenBy(r => r.Product, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>Reorder quantity, else fill up to max, else up to min.</summary>
    public static decimal Suggested(StockRule rule, decimal onHand)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule.ReorderQty ?? Math.Max(0, (rule.MaxQty ?? rule.MinQty) - Math.Max(0, onHand));
    }

    // ---- zone sources --------------------------------------------------------------------------

    public async Task<IReadOnlyList<ZoneSourcesDto>> ZoneSourcesAsync(CancellationToken ct = default)
    {
        var rows = await db.Set<ZoneSource>().AsNoTracking().Where(z => !z.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
        return rows.GroupBy(z => z.BranchId).Select(g => new ZoneSourcesDto(g.Key,
            g.FirstOrDefault(z => z.Zone == ProductionZone.Kitchen)?.WarehouseId,
            g.FirstOrDefault(z => z.Zone == ProductionZone.Bar)?.WarehouseId)).ToList();
    }

    /// <summary>Sets a branch's kitchen and bar source warehouses; they must be warehouses of that branch that sell.</summary>
    public async Task<InventoryResult> SaveZoneSourcesAsync(ZoneSourcesDto r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        foreach (var id in new[] { r.KitchenWarehouseId, r.BarWarehouseId }.OfType<Guid>())
        {
            var w = await db.Set<Warehouse>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct).ConfigureAwait(false);
            if (w is null || w.BranchId != r.BranchId || !w.AllowSales || !w.IsActive)
            {
                return InventoryResult.Fail("zone.warehouse", "Choose an active warehouse of this branch that allows sales.");
            }
        }

        var old = await db.Set<ZoneSource>().Where(z => z.BranchId == r.BranchId && !z.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
        db.RemoveRange(old);
        if (r.KitchenWarehouseId is { } kitchen)
        {
            db.Add(new ZoneSource(r.BranchId, ProductionZone.Kitchen, kitchen));
        }

        if (r.BarWarehouseId is { } bar)
        {
            db.Add(new ZoneSource(r.BranchId, ProductionZone.Bar, bar));
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(r.BranchId);
    }

    /// <summary>
    /// Orders candidate warehouses as the POS tries them (PRODUCTS-INVENTORY §3.7): the source of the
    /// product's production zone at the branch, then the user's default, then the rest by sort order.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> OrderCandidatesAsync(Guid productId, Guid branchId, IReadOnlyCollection<Guid> candidates, Guid? userDefault, CancellationToken ct = default)
    {
        var product = await db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId, ct).ConfigureAwait(false);
        var zone = product?.ProductionZone ?? ProductionZone.None;
        if (zone == ProductionZone.None && product?.CategoryId is { } categoryId)
        {
            zone = await db.Set<Category>().AsNoTracking().Where(c => c.Id == categoryId).Select(c => c.ProductionZone).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        }

        var source = zone == ProductionZone.None ? (Guid?)null
            : await db.Set<ZoneSource>().AsNoTracking().Where(z => z.BranchId == branchId && z.Zone == zone && !z.IsDeleted)
                .Select(z => (Guid?)z.WarehouseId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var sort = await db.Set<Warehouse>().AsNoTracking().Where(w => candidates.Contains(w.Id))
            .Select(w => new { w.Id, w.BranchId, w.Sort, w.Name }).ToListAsync(ct).ConfigureAwait(false);
        return sort
            .OrderBy(w => w.Id == source ? 0 : w.Id == userDefault ? 1 : w.BranchId == branchId ? 2 : 3)
            .ThenBy(w => w.Sort).ThenBy(w => w.Name, StringComparer.CurrentCulture)
            .Select(w => w.Id).ToList();
    }

    private static Guid? NullIfEmpty(Guid id) => id == Guid.Empty ? null : id;
}

/// <summary>
/// Raises the low-stock alert when a posting takes a product below its minimum (PRODUCTS-INVENTORY
/// §3.5 "Alerts": by event, not a daily scan). The stock writer records the quantity before its
/// first change in a request; after the request the committed quantity is compared, so a
/// rolled-back posting raises nothing and a product already below its minimum isn't repeated.
/// </summary>
public sealed class LowStockMonitor(ErpPosDbContext db, INotifier? notifier = null, INotificationAudience? audience = null)
{
    private readonly Dictionary<(Guid Warehouse, Guid Product, Guid Variant), decimal> _before = [];

    public bool HasWork => _before.Count > 0;

    internal async Task TouchAsync(Guid warehouseId, Guid productId, Guid variantId, CancellationToken ct)
    {
        if (!_before.ContainsKey((warehouseId, productId, variantId)))
        {
            _before[(warehouseId, productId, variantId)] = await OnHandAsync(warehouseId, productId, variantId, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Checks what was touched and notifies; returns the alerts raised (for tests and logs).</summary>
    public async Task<IReadOnlyList<string>> FlushAsync(CancellationToken ct = default)
    {
        var touched = _before.ToList();
        _before.Clear();
        var alerts = new List<string>();
        foreach (var ((warehouseId, productId, variantId), before) in touched)
        {
            var rules = await db.Set<StockRule>().AsNoTracking().Where(r => r.ProductId == productId && !r.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
            if (StockRuleService.Effective(rules, warehouseId, variantId) is not { MinQty: > 0 } rule || before < rule.MinQty)
            {
                continue;
            }

            var after = await OnHandAsync(warehouseId, productId, variantId, ct).ConfigureAwait(false);
            if (after >= rule.MinQty)
            {
                continue;
            }

            var product = await db.Set<Product>().AsNoTracking().FirstAsync(p => p.Id == productId, ct).ConfigureAwait(false);
            var variant = variantId == Guid.Empty ? null
                : await db.Set<Variant>().AsNoTracking().Where(v => v.Id == variantId).Select(v => v.Label).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            var unit = await db.Set<Unit>().AsNoTracking().Where(u => u.Id == product.BaseUnitId).Select(u => u.Symbol).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            var warehouse = await db.Set<Warehouse>().AsNoTracking().Where(w => w.Id == warehouseId).Select(w => w.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            var text = string.Create(CultureInfo.InvariantCulture,
                $"{product.Name}{(variant is null ? string.Empty : " · " + variant)} · {warehouse}: {after:0.###} {unit} (min {rule.MinQty:0.###})");
            alerts.Add(text);

            if (notifier is not null)
            {
                // The people who receive stock at that warehouse (store keepers) reorder; inventory managers and
                // admins (who see every warehouse without being assigned) are told too.
                var users = await db.Set<UserWarehouse>().AsNoTracking().Where(u => u.WarehouseId == warehouseId && u.CanReceive && !u.IsDeleted)
                    .Select(u => u.UserId).ToListAsync(ct).ConfigureAwait(false);
                if (audience is not null)
                {
                    users.AddRange(await audience.UsersWithPermissionAsync(InventoryPermissions.Setup, ct).ConfigureAwait(false));
                }
                await notifier.NotifyUsersAsync(users, new NotificationMessage("stock.low", "Notify_stock_low", text, "stock"), ct).ConfigureAwait(false);
            }
        }

        return alerts;
    }

    private Task<decimal> OnHandAsync(Guid warehouseId, Guid productId, Guid variantId, CancellationToken ct) =>
        db.Set<StockBalance>().AsNoTracking()
            .Where(b => b.WarehouseId == warehouseId && b.ProductId == productId && b.VariantId == variantId)
            .SumAsync(b => b.QtyOnHand, ct);
}
