using ErpPos.SharedKernel;

namespace ErpPos.Inventory.Domain;

public enum WarehouseKind
{
    Store = 0,
    Kitchen = 1,
    Bar = 2,
    Central = 3,

    /// <summary>Goods on the way between warehouses (one per company, used by transfers).</summary>
    Transit = 4,
}

/// <summary>A place where stock is kept. Belongs to a branch, or to the company (central) when no branch.</summary>
public sealed class Warehouse : Entity
{
    private Warehouse()
    {
    }

    public Warehouse(string code, string name, Guid? branchId, WarehouseKind kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        Code = code.Trim().ToUpperInvariant();
        Rename(name);
        BranchId = branchId;
        Kind = kind;
        AllowSales = kind is WarehouseKind.Store or WarehouseKind.Kitchen or WarehouseKind.Bar;
        IsActive = true;
    }

    public string Code { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public Guid? BranchId { get; set; }

    public WarehouseKind Kind { get; set; }

    public string? Address { get; set; }

    /// <summary>POS and invoices may take stock from here.</summary>
    public bool AllowSales { get; set; }

    /// <summary>Lets stock go below zero here even when the product doesn't (null = product decides).</summary>
    public bool? AllowNegative { get; set; }

    /// <summary>Order in the POS warehouse picker ("nearest first").</summary>
    public int Sort { get; set; }

    public bool IsActive { get; set; }

    public void Rename(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }
}

/// <summary>A location inside a warehouse (row / shelf).</summary>
public sealed class Bin : Entity
{
    private Bin()
    {
    }

    public Bin(Guid warehouseId, string code, string? description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        WarehouseId = warehouseId;
        Code = code.Trim().ToUpperInvariant();
        Description = description;
    }

    public Guid WarehouseId { get; private set; }

    public string Code { get; private set; } = string.Empty;

    public string? Description { get; set; }
}

/// <summary>
/// Which warehouses a user works with (PRODUCTS-INVENTORY §3.6, fixes P14/P21): one table, no
/// implicit "all"; one default per branch. Admins see every warehouse.
/// </summary>
public sealed class UserWarehouse : Entity
{
    private UserWarehouse()
    {
    }

    public UserWarehouse(Guid userId, Guid warehouseId)
    {
        UserId = userId;
        WarehouseId = warehouseId;
    }

    public Guid UserId { get; private set; }

    public Guid WarehouseId { get; private set; }

    public bool IsDefault { get; set; }

    public bool CanSell { get; set; } = true;

    public bool CanReceive { get; set; } = true;

    public bool CanTransfer { get; set; } = true;
}
