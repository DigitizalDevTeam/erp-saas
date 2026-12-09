using ErpPos.SharedKernel;

namespace ErpPos.Inventory.Domain;

/// <summary>From a menu dish, or a dish made up on the spot for a guest (with its own ingredients).</summary>
public enum DailySpecialKind
{
    FromDish = 0,
    OnTheSpot = 1,
}

public enum DailySpecialStatus
{
    Active = 0,
    Cancelled = 1,
}

/// <summary>
/// Plate of the day (erp-saas Daily Specials): a dish sold on its date only, at its own price. It has its own
/// product (hidden from the POS) so the menu dish is never changed; the POS shows it only on <see cref="Date"/>,
/// and a sale takes its ingredients through its recipe like any other dish.
/// </summary>
public sealed class DailySpecial : Entity
{
    private DailySpecial()
    {
    }

    public DailySpecial(DateOnly date, Guid productId, Guid? sourceProductId, DailySpecialKind kind, decimal price, decimal plannedQty)
    {
        Date = date;
        ProductId = productId;
        SourceProductId = sourceProductId;
        Kind = kind;
        Price = price;
        PlannedQty = plannedQty;
    }

    public DateOnly Date { get; private set; }

    /// <summary>The special's own product (what the POS sells).</summary>
    public Guid ProductId { get; private set; }

    /// <summary>The menu dish it was made from (null for an on-the-spot dish).</summary>
    public Guid? SourceProductId { get; private set; }

    public DailySpecialKind Kind { get; private set; }

    public decimal Price { get; set; }

    /// <summary>Portions the chef plans to make (about 20 in erp-saas); a guide, not a limit.</summary>
    public decimal PlannedQty { get; set; }

    public DailySpecialStatus Status { get; set; }

    public string? Note { get; set; }
}
