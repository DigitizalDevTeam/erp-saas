using ErpPos.SharedKernel;

namespace ErpPos.Inventory.Domain;

public enum TransferStatus
{
    Draft = 0,

    /// <summary>Out of the source, into the in-transit warehouse.</summary>
    Sent = 1,

    /// <summary>Into the destination (differences recorded as transit losses).</summary>
    Received = 2,

    Cancelled = 3,
}

/// <summary>
/// Moving stock between warehouses (PRODUCTS-INVENTORY §3.5, fixes P4): draft → sent (in transit)
/// → received, with lots and serials travelling with the goods and differences recorded.
/// </summary>
public sealed class StockTransfer : Entity
{
    private StockTransfer()
    {
    }

    public StockTransfer(string number, DateOnly date, Guid fromWarehouseId, Guid toWarehouseId)
    {
        Number = number;
        Date = date;
        FromWarehouseId = fromWarehouseId;
        ToWarehouseId = toWarehouseId;
    }

    public string Number { get; private set; } = string.Empty;

    public DateOnly Date { get; private set; }

    public Guid FromWarehouseId { get; private set; }

    public Guid ToWarehouseId { get; private set; }

    public TransferStatus Status { get; set; }

    public string? Note { get; set; }

    public DateTime? SentAtUtc { get; set; }

    public Guid? SentBy { get; set; }

    public DateTime? ReceivedAtUtc { get; set; }

    public Guid? ReceivedBy { get; set; }
}

public sealed class StockTransferLine : Entity
{
    private StockTransferLine()
    {
    }

    public StockTransferLine(Guid transferId, Guid productId, decimal qty, Guid unitId, decimal baseQty)
    {
        TransferId = transferId;
        ProductId = productId;
        Qty = qty;
        UnitId = unitId;
        BaseQty = baseQty;
    }

    public Guid TransferId { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid VariantId { get; set; }

    /// <summary>As entered, in <see cref="UnitId"/>.</summary>
    public decimal Qty { get; private set; }

    public Guid UnitId { get; private set; }

    /// <summary>Quantity sent, in the stock unit.</summary>
    public decimal BaseQty { get; private set; }

    /// <summary>Send only from this lot (null = by the lot policy).</summary>
    public string? LotNo { get; set; }

    /// <summary>Serials sent, one per line of text.</summary>
    public string? Serials { get; set; }

    /// <summary>Quantity that arrived (stock unit); the rest is a transit loss.</summary>
    public decimal? ReceivedQty { get; set; }
}

public enum CountStatus
{
    /// <summary>Snapshot taken; quantities are being counted.</summary>
    Counting = 0,

    Posted = 1,

    Cancelled = 2,
}

/// <summary>
/// Stock count (PRODUCTS-INVENTORY §3.5): the system quantities are frozen when the count starts,
/// people count, the differences are reviewed and posted as one set of count movements.
/// </summary>
public sealed class StockCount : Entity
{
    private StockCount()
    {
    }

    public StockCount(string number, DateOnly date, Guid warehouseId)
    {
        Number = number;
        Date = date;
        WarehouseId = warehouseId;
    }

    public string Number { get; private set; } = string.Empty;

    public DateOnly Date { get; private set; }

    public Guid WarehouseId { get; private set; }

    /// <summary>Only this category (and its sub-categories); null = the whole warehouse.</summary>
    public Guid? CategoryId { get; set; }

    public CountStatus Status { get; set; }

    public string? Note { get; set; }

    public DateTime? PostedAtUtc { get; set; }

    public Guid? PostedBy { get; set; }
}

public sealed class StockCountLine : Entity
{
    private StockCountLine()
    {
    }

    public StockCountLine(Guid countId, Guid productId, Guid lotId, decimal systemQty)
    {
        CountId = countId;
        ProductId = productId;
        LotId = lotId;
        SystemQty = systemQty;
    }

    public Guid CountId { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid VariantId { get; set; }

    /// <summary><see cref="Guid.Empty"/> when not lot-tracked.</summary>
    public Guid LotId { get; private set; }

    /// <summary>Quantity on hand when the count started (stock unit).</summary>
    public decimal SystemQty { get; private set; }

    /// <summary>What was counted; null = not counted yet (no change is posted for it).</summary>
    public decimal? CountedQty { get; set; }
}
