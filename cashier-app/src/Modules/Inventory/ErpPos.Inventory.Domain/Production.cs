using ErpPos.SharedKernel;

namespace ErpPos.Inventory.Domain;

public enum ProductionStatus
{
    Planned = 0,

    /// <summary>Ingredients taken from the kitchen warehouse.</summary>
    Started = 1,

    /// <summary>The prepared item is in stock.</summary>
    Completed = 2,

    Cancelled = 3,
}

/// <summary>
/// A kitchen production order (PHASE-05 module 12): make a quantity of a prepared item from its
/// approved recipe. Starting takes the ingredients (scaled from the recipe yield, with loss %);
/// completing brings the item into stock at the cost of what was used, with a lot and expiry.
/// </summary>
public sealed class ProductionOrder : Entity
{
    private ProductionOrder()
    {
    }

    public ProductionOrder(string number, Guid productId, Guid variantId, decimal plannedQty, Guid warehouseId, DateOnly date)
    {
        Number = number;
        ProductId = productId;
        VariantId = variantId;
        PlannedQty = plannedQty;
        WarehouseId = warehouseId;
        Date = date;
    }

    public string Number { get; private set; } = string.Empty;

    public Guid ProductId { get; private set; }

    public Guid VariantId { get; private set; }

    public Guid? RecipeId { get; set; }

    /// <summary>In the product's base unit.</summary>
    public decimal PlannedQty { get; set; }

    /// <summary>What actually came out (yield variance = actual vs planned).</summary>
    public decimal ProducedQty { get; set; }

    /// <summary>Kitchen warehouse: ingredients out of it, the prepared item into it.</summary>
    public Guid WarehouseId { get; private set; }

    public DateOnly Date { get; private set; }

    public Guid? PlanId { get; set; }

    public ProductionStatus Status { get; set; }

    public decimal IngredientCost { get; set; }

    public string? LotNo { get; set; }

    public DateOnly? ExpiryDate { get; set; }

    public string? Note { get; set; }

    public DateTime? StartedAtUtc { get; set; }

    public DateTime? CompletedAtUtc { get; set; }
}

/// <summary>A day's production plan: expected guests (instead of hotel occupancy, D6) and portions per guest per item.</summary>
public sealed class ProductionPlan : Entity
{
    private ProductionPlan()
    {
    }

    public ProductionPlan(DateOnly date, Guid warehouseId, int expectedGuests)
    {
        Date = date;
        WarehouseId = warehouseId;
        ExpectedGuests = expectedGuests;
    }

    public DateOnly Date { get; private set; }

    public Guid WarehouseId { get; private set; }

    public int ExpectedGuests { get; set; }

    public string? Note { get; set; }
}

public sealed class ProductionPlanLine : Entity, INotAudited
{
    private ProductionPlanLine()
    {
    }

    public ProductionPlanLine(Guid planId, Guid productId, decimal perGuest, decimal extra)
    {
        PlanId = planId;
        ProductId = productId;
        PerGuest = perGuest;
        Extra = extra;
    }

    public Guid PlanId { get; private set; }

    public Guid ProductId { get; private set; }

    /// <summary>Base units per expected guest (e.g. 0.15 kg of rice).</summary>
    public decimal PerGuest { get; private set; }

    /// <summary>Fixed amount on top (buffer).</summary>
    public decimal Extra { get; private set; }
}
