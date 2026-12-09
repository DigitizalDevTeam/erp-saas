using ErpPos.SharedKernel;

namespace ErpPos.Inventory.Domain;

public enum BuffetStatus
{
    Draft = 0,
    Prepared = 1,
    Completed = 2,
    Cancelled = 3,
}

/// <summary>
/// Buffet event (erp-saas Buffet Events): charged per cover, never per dish, but stock is still controlled.
/// The chef plans the day before for the expected covers; Prepare makes the recipe lines (production orders);
/// after service, Close records per line what was used, left over and wasted (used + leftover + waste = prepared).
/// </summary>
public sealed class BuffetEvent : Entity
{
    private BuffetEvent()
    {
    }

    public BuffetEvent(string number, DateOnly date, Guid warehouseId)
    {
        Number = number;
        Date = date;
        WarehouseId = warehouseId;
    }

    public string Number { get; private set; } = string.Empty;

    public DateOnly Date { get; set; }

    /// <summary>Breakfast, lunch, dinner… (free text).</summary>
    public string? MealService { get; set; }

    public Guid WarehouseId { get; set; }

    public int Covers { get; set; }

    public decimal PricePerCover { get; set; }

    public BuffetStatus Status { get; set; }

    public string? Note { get; set; }

    public string? FoodSafetyNote { get; set; }

    public DateTime? PreparedAtUtc { get; set; }

    public DateTime? ClosedAtUtc { get; set; }
}

public sealed class BuffetLine : Entity
{
    private BuffetLine()
    {
    }

    public BuffetLine(Guid eventId, Guid productId)
    {
        EventId = eventId;
        ProductId = productId;
    }

    public Guid EventId { get; private set; }

    public Guid ProductId { get; private set; }

    /// <summary>Quantity per cover (0 = <see cref="PlannedQty"/> entered directly).</summary>
    public decimal PerCover { get; set; }

    public decimal PlannedQty { get; set; }

    /// <summary>Made through a production order (the product has an approved recipe); otherwise served as it is from stock.</summary>
    public Guid? ProductionOrderId { get; set; }

    public bool IsPrepared { get; set; }

    public decimal UsedQty { get; set; }

    public decimal LeftoverQty { get; set; }

    public decimal WasteQty { get; set; }

    public int Sort { get; set; }
}
