using ErpPos.SharedKernel;

namespace ErpPos.Inventory.Domain;

/// <summary>
/// Min / max / reorder quantity of a product (PRODUCTS-INVENTORY §3.3 inv_stock_rule). A rule for one
/// warehouse beats the rule for all warehouses; a rule for one variant beats the rule for the product.
/// Quantities are in the product's stock unit and may have decimals (2.5 kg).
/// </summary>
public sealed class StockRule : Entity
{
    private StockRule()
    {
    }

    public StockRule(Guid productId, Guid variantId, Guid warehouseId)
    {
        ProductId = productId;
        VariantId = variantId;
        WarehouseId = warehouseId;
    }

    public Guid ProductId { get; private set; }

    /// <summary><see cref="Guid.Empty"/> = every variant (each variant is checked on its own).</summary>
    public Guid VariantId { get; private set; }

    /// <summary><see cref="Guid.Empty"/> = every warehouse (each warehouse is checked on its own).</summary>
    public Guid WarehouseId { get; private set; }

    /// <summary>Going below this raises the low-stock alert.</summary>
    public decimal MinQty { get; set; }

    /// <summary>Fill up to this when reordering (optional).</summary>
    public decimal? MaxQty { get; set; }

    /// <summary>Fixed quantity to reorder (optional; otherwise max − on hand).</summary>
    public decimal? ReorderQty { get; set; }
}

/// <summary>
/// Where a branch's kitchen or bar takes its stock from (PRODUCTS-INVENTORY §3.5 / §3.7 candidate 1):
/// kitchen items from the kitchen store, drinks from the bar store.
/// </summary>
public sealed class ZoneSource : Entity
{
    private ZoneSource()
    {
    }

    public ZoneSource(Guid branchId, ProductionZone zone, Guid warehouseId)
    {
        BranchId = branchId;
        Zone = zone;
        WarehouseId = warehouseId;
    }

    public Guid BranchId { get; private set; }

    public ProductionZone Zone { get; private set; }

    public Guid WarehouseId { get; set; }
}
