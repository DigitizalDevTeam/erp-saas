using ErpPos.SharedKernel;

namespace ErpPos.Sales.Domain;

/// <summary>A room / terrace of a restaurant branch (erp-saas <c>PosArea</c>).</summary>
public sealed class DiningArea : Entity
{
    private DiningArea()
    {
    }

    public DiningArea(Guid branchId, string name)
    {
        BranchId = branchId;
        Name = name;
        IsActive = true;
    }

    public Guid BranchId { get; set; }

    public string Name { get; set; } = string.Empty;

    public int Sort { get; set; }

    public bool IsActive { get; set; }
}

/// <summary>A table (erp-saas <c>PosTable</c>); its status comes from the open order on it, never stored twice.</summary>
public sealed class DiningTable : Entity
{
    private DiningTable()
    {
    }

    public DiningTable(Guid areaId, Guid branchId, string name, int seats)
    {
        AreaId = areaId;
        BranchId = branchId;
        Name = name;
        Seats = seats;
        IsActive = true;
    }

    public Guid AreaId { get; set; }

    public Guid BranchId { get; set; }

    public string Name { get; set; } = string.Empty;

    public int Seats { get; set; }

    public int Sort { get; set; }

    /// <summary>Floor layout: position and size on the area plan (grid units, 1 unit = 40 px); a table not placed yet has none.</summary>
    public int? PosX { get; set; }

    public int? PosY { get; set; }

    public int Width { get; set; } = 2;

    public int Height { get; set; } = 2;

    /// <summary>0 square, 1 round.</summary>
    public int Shape { get; set; }

    public bool IsActive { get; set; }
}

public enum OrderType
{
    DineIn = 0,
    Takeaway = 1,
    Delivery = 2,

    /// <summary>Self-service kiosk order (paid at the counter).</summary>
    Kiosk = 3,
}

public enum TableOrderStatus
{
    Open = 0,
    Paid = 1,
    Cancelled = 2,

    /// <summary>Joined into another check (its lines moved there).</summary>
    Merged = 3,
}

/// <summary>
/// An open restaurant order (a table's check, or a takeaway / delivery order). Lines are added when
/// sent to production; paying turns it into a POS sale in the open shift.
/// </summary>
public sealed class TableOrder : Entity
{
    private TableOrder()
    {
    }

    public TableOrder(Guid branchId, Guid tillId, Guid? shiftId, Guid warehouseId, OrderType type, Guid? tableId, DateOnly businessDate, DateTime openedAtUtc, Guid? waiterId)
    {
        BranchId = branchId;
        TillId = tillId;
        ShiftId = shiftId;
        WarehouseId = warehouseId;
        Type = type;
        TableId = tableId;
        BusinessDate = businessDate;
        OpenedAtUtc = openedAtUtc;
        WaiterId = waiterId;
        Status = TableOrderStatus.Open;
    }

    /// <summary>Short number of the day per branch ("12"), shown on tickets and the production screen.</summary>
    public string Number { get; set; } = string.Empty;

    public Guid BranchId { get; private set; }

    public Guid TillId { get; private set; }

    public Guid? ShiftId { get; set; }

    public Guid WarehouseId { get; private set; }

    public OrderType Type { get; private set; }

    public Guid? TableId { get; set; }

    public int Guests { get; set; }

    public Guid? WaiterId { get; set; }

    public string? CustomerName { get; set; }

    public string? CustomerPhone { get; set; }

    public string? Note { get; set; }

    public DateOnly BusinessDate { get; private set; }

    public DateTime OpenedAtUtc { get; private set; }

    public TableOrderStatus Status { get; set; }

    public DateTime? ClosedAtUtc { get; set; }

    /// <summary>The POS sale made when it was paid.</summary>
    public Guid? SaleId { get; set; }

    public string? CancelReason { get; set; }

    /// <summary>How many times it was sent to production (each send is a "round" on the tickets).</summary>
    public int Rounds { get; set; }
}

/// <summary>Production state of a sent line (PLAN §3.2a): pending → in preparation → ready → served, or cancelled.</summary>
public enum OrderLineStatus
{
    Pending = 0,
    InPreparation = 1,
    Ready = 2,
    Served = 3,
    Cancelled = 4,
}

public sealed class TableOrderLine : Entity
{
    private TableOrderLine()
    {
    }

    public TableOrderLine(Guid orderId, int round, Guid productId, Guid? variantId, string description, decimal qty, Guid warehouseId, DateTime sentAtUtc, Guid? sentBy)
    {
        OrderId = orderId;
        Round = round;
        ProductId = productId;
        VariantId = variantId;
        Description = description;
        Qty = qty;
        WarehouseId = warehouseId;
        SentAtUtc = sentAtUtc;
        SentBy = sentBy;
        Status = OrderLineStatus.Pending;
    }

    /// <summary>The check it is on (lines move between checks and tables; their stock moves with them).</summary>
    public Guid OrderId { get; set; }

    public int Round { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid? VariantId { get; private set; }

    public string Description { get; private set; } = string.Empty;

    /// <summary>Changes only when part of the line is split to another check.</summary>
    public decimal Qty { get; set; }

    /// <summary>Price per unit as charged (branch price, options), tax as set on the product.</summary>
    public decimal UnitPrice { get; set; }

    public bool PriceIncludesTax { get; set; } = true;

    public decimal TaxRate { get; set; }

    /// <summary>Chosen options / substitutions (same JSON as the POS sale line).</summary>
    public string? OptionsJson { get; set; }

    /// <summary>Note for the kitchen ("no onion").</summary>
    public string? Note { get; set; }

    /// <summary>0 none (not prepared), 1 kitchen, 2 bar.</summary>
    public int Zone { get; set; }

    public int PrepMinutes { get; set; }

    public Guid WarehouseId { get; private set; }

    public OrderLineStatus Status { get; set; }

    public DateTime SentAtUtc { get; private set; }

    public Guid? SentBy { get; private set; }

    public DateTime? StartedAtUtc { get; set; }

    public DateTime? ReadyAtUtc { get; set; }

    public DateTime? ServedAtUtc { get; set; }

    /// <summary>The line whose stock movements this line draws on (itself, or the line it was split from).</summary>
    public Guid StockLineId { get; set; }

    /// <summary>Share of that line's stock this line owns (1, or less after a split).</summary>
    public decimal StockShare { get; set; } = 1;

    /// <summary>Cost of what left stock when it was sent.</summary>
    public decimal CostAmount { get; set; }

    public Guid? NegativeApprovalId { get; set; }

    public DateTime? VoidedAtUtc { get; set; }

    public Guid? VoidedBy { get; set; }

    public string? VoidReason { get; set; }

    public Guid? VoidApprovalId { get; set; }

    /// <summary>Voided before preparation: the stock went back. Otherwise it stays used (kitchen loss).</summary>
    public bool StockReturned { get; set; }
}
