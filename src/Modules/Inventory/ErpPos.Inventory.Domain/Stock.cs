using ErpPos.SharedKernel;

namespace ErpPos.Inventory.Domain;

/// <summary>Why stock moved: one fixed list, never free text (PRODUCTS-INVENTORY §3.4, fixes P2).</summary>
public enum MovementType
{
    Opening = 0,
    Receipt = 1,
    PurchaseReceipt = 2,
    PurchaseReturn = 3,
    Sale = 4,
    SaleReturn = 5,
    PosSale = 6,
    PosVoid = 7,
    TransferOut = 8,
    TransferIn = 9,
    AdjustmentIn = 10,
    AdjustmentOut = 11,
    Loss = 12,
    InternalConsumption = 13,
    CountAdjustment = 14,
    ProductionConsume = 15,
    ProductionOutput = 16,
    KitchenLoss = 17,
}

/// <summary>
/// One line of the stock ledger, the single source of truth (§3.1). Never changed or deleted:
/// a void posts a reversal pointing at the original. Quantities are in the product's base unit,
/// + in / − out. Not in the change audit (the ledger is its own history).
/// </summary>
public sealed class StockMovement : Entity, INotAudited
{
    private StockMovement()
    {
    }

    public StockMovement(DateOnly businessDate, DateTime postedAtUtc, Guid warehouseId, Guid productId, Guid variantId, Guid lotId,
        decimal qty, decimal unitCost, MovementType type, string sourceType, Guid sourceId)
    {
        BusinessDate = businessDate;
        PostedAtUtc = postedAtUtc;
        WarehouseId = warehouseId;
        ProductId = productId;
        VariantId = variantId;
        LotId = lotId;
        Qty = qty;
        UnitCost = unitCost;
        TotalCost = Math.Round(qty * unitCost, Money.StoragePrecision);
        MovementType = type;
        SourceType = sourceType;
        SourceId = sourceId;
    }

    public DateOnly BusinessDate { get; private set; }

    public DateTime PostedAtUtc { get; private set; }

    public Guid WarehouseId { get; private set; }

    public Guid ProductId { get; private set; }

    /// <summary><see cref="Guid.Empty"/> when the product has no variants (keeps unique keys simple).</summary>
    public Guid VariantId { get; private set; }

    /// <summary><see cref="Guid.Empty"/> when not lot-tracked.</summary>
    public Guid LotId { get; private set; }

    public Guid? SerialId { get; set; }

    public decimal Qty { get; private set; }

    public decimal UnitCost { get; private set; }

    public decimal TotalCost { get; private set; }

    /// <summary>Books a stock-in at an exact total (e.g. a production batch at its ingredient cost), so unit-cost rounding leaves nothing behind.</summary>
    public void SetExactTotal(decimal total) => TotalCost = Math.Round(total, Money.StoragePrecision);

    public MovementType MovementType { get; private set; }

    /// <summary>The document that caused it, e.g. "stock_receipt", "pos_sale".</summary>
    public string SourceType { get; private set; } = string.Empty;

    public Guid SourceId { get; private set; }

    public Guid? SourceLineId { get; set; }

    public Guid? ReversalOfId { get; set; }

    /// <summary>The manager approval that allowed this movement to go below zero.</summary>
    public Guid? NegativeApprovalId { get; set; }

    public Guid? UserId { get; set; }

    public string? Note { get; set; }
}

/// <summary>Quantity on hand per warehouse / product / variant / lot: a summary kept only by the stock service.</summary>
public sealed class StockBalance : Entity, INotAudited
{
    private StockBalance()
    {
    }

    public StockBalance(Guid warehouseId, Guid productId, Guid variantId, Guid lotId)
    {
        WarehouseId = warehouseId;
        ProductId = productId;
        VariantId = variantId;
        LotId = lotId;
    }

    public Guid WarehouseId { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid VariantId { get; private set; }

    public Guid LotId { get; private set; }

    public decimal QtyOnHand { get; set; }

    public Guid? LastMovementId { get; set; }
}

/// <summary>
/// Moving weighted average cost and total quantity per warehouse / product / variant (decision 11:
/// average per warehouse). Out movements are valued at this cost.
/// </summary>
public sealed class StockCost : Entity, INotAudited
{
    private StockCost()
    {
    }

    public StockCost(Guid warehouseId, Guid productId, Guid variantId)
    {
        WarehouseId = warehouseId;
        ProductId = productId;
        VariantId = variantId;
    }

    public Guid WarehouseId { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid VariantId { get; private set; }

    public decimal QtyOnHand { get; set; }

    public decimal AvgCost { get; set; }
}

/// <summary>A batch of a lot-tracked product (lot number, expiry).</summary>
public sealed class Lot : Entity
{
    private Lot()
    {
    }

    public Lot(Guid productId, Guid variantId, string lotNo, DateOnly? mfgDate, DateOnly? expiryDate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lotNo);
        ProductId = productId;
        VariantId = variantId;
        LotNo = lotNo.Trim().ToUpperInvariant();
        MfgDate = mfgDate;
        ExpiryDate = expiryDate;
    }

    public Guid ProductId { get; private set; }

    public Guid VariantId { get; private set; }

    public string LotNo { get; private set; } = string.Empty;

    public DateOnly? MfgDate { get; set; }

    public DateOnly? ExpiryDate { get; set; }
}

public enum SerialStatus
{
    InStock = 0,
    Reserved = 1,
    Sold = 2,
    Returned = 3,
    Scrapped = 4,
}

/// <summary>One unit of a serial-tracked product.</summary>
public sealed class SerialUnit : Entity
{
    private SerialUnit()
    {
    }

    public SerialUnit(Guid productId, Guid variantId, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        ProductId = productId;
        VariantId = variantId;
        Value = value.Trim().ToUpperInvariant();
    }

    public Guid ProductId { get; private set; }

    public Guid VariantId { get; private set; }

    public string Value { get; private set; } = string.Empty;

    public SerialStatus Status { get; set; }

    /// <summary>Where it is while in stock.</summary>
    public Guid? WarehouseId { get; set; }

    public DateOnly? WarrantyEnd { get; set; }

    public Guid? SoldSourceId { get; set; }
}

public enum StockReceiptKind
{
    /// <summary>Stock already there when the system starts.</summary>
    Opening = 0,

    /// <summary>Goods received without a purchase document.</summary>
    Receipt = 1,
}

/// <summary>Stock introduction / opening stock document (numbered, posted at once).</summary>
public sealed class StockReceipt : Entity
{
    private StockReceipt()
    {
    }

    public StockReceipt(string number, DateOnly date, Guid warehouseId, StockReceiptKind kind)
    {
        Number = number;
        Date = date;
        WarehouseId = warehouseId;
        Kind = kind;
    }

    public string Number { get; private set; } = string.Empty;

    public DateOnly Date { get; private set; }

    public Guid WarehouseId { get; private set; }

    public StockReceiptKind Kind { get; private set; }

    public string? Note { get; set; }

    /// <summary>Set when it was voided (its movements were reversed).</summary>
    public DateTime? VoidedAtUtc { get; set; }
}

public sealed class StockReceiptLine : Entity
{
    private StockReceiptLine()
    {
    }

    public StockReceiptLine(Guid receiptId, Guid productId, decimal qty, Guid unitId, decimal baseQty, decimal unitCost)
    {
        ReceiptId = receiptId;
        ProductId = productId;
        Qty = qty;
        UnitId = unitId;
        BaseQty = baseQty;
        UnitCost = unitCost;
    }

    public Guid ReceiptId { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid VariantId { get; set; }

    /// <summary>As entered, in <see cref="UnitId"/>.</summary>
    public decimal Qty { get; private set; }

    public Guid UnitId { get; private set; }

    /// <summary>The same quantity in the product's stock unit.</summary>
    public decimal BaseQty { get; private set; }

    /// <summary>Cost per stock unit.</summary>
    public decimal UnitCost { get; private set; }

    public string? LotNo { get; set; }

    public DateOnly? ExpiryDate { get; set; }

    /// <summary>Serial numbers, one per line of text.</summary>
    public string? Serials { get; set; }
}

public enum AdjustmentKind
{
    /// <summary>Broken, stolen, spoiled: stock out, needs a reason.</summary>
    Loss = 0,

    /// <summary>Expired or unusable goods removed: stock out.</summary>
    WriteOff = 1,

    /// <summary>Fix a wrong quantity: in or out.</summary>
    Correction = 2,

    /// <summary>Used by the business itself (cleaning, staff meals): stock out.</summary>
    InternalUse = 3,
}

/// <summary>Losses, write-offs, corrections and internal use (reason, issuer, authorized by, witness).</summary>
public sealed class StockAdjustment : Entity
{
    private StockAdjustment()
    {
    }

    public StockAdjustment(string number, DateOnly date, Guid warehouseId, AdjustmentKind kind, string reason)
    {
        Number = number;
        Date = date;
        WarehouseId = warehouseId;
        Kind = kind;
        Reason = reason;
    }

    public string Number { get; private set; } = string.Empty;

    public DateOnly Date { get; private set; }

    public Guid WarehouseId { get; private set; }

    public AdjustmentKind Kind { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public Guid? IssuedBy { get; set; }

    /// <summary>The manager whose approval allowed it (when the issuer needed one).</summary>
    public Guid? ApprovalId { get; set; }

    public string? Witness { get; set; }

    public DateTime? VoidedAtUtc { get; set; }
}

public sealed class StockAdjustmentLine : Entity
{
    private StockAdjustmentLine()
    {
    }

    public StockAdjustmentLine(Guid adjustmentId, Guid productId, decimal qty, Guid unitId, decimal baseQty)
    {
        AdjustmentId = adjustmentId;
        ProductId = productId;
        Qty = qty;
        UnitId = unitId;
        BaseQty = baseQty;
    }

    public Guid AdjustmentId { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid VariantId { get; set; }

    /// <summary>Positive = in, negative = out (only corrections may be positive).</summary>
    public decimal Qty { get; private set; }

    public Guid UnitId { get; private set; }

    public decimal BaseQty { get; private set; }

    public string? LotNo { get; set; }

    public string? Serials { get; set; }

    /// <summary>Value at the moment of posting (cost × qty), for loss reports.</summary>
    public decimal TotalCost { get; set; }
}
