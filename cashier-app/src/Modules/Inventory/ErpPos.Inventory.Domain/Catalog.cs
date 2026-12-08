using ErpPos.SharedKernel;

namespace ErpPos.Inventory.Domain;

/// <summary>What a product is; decides how stock moves (PRODUCTS-INVENTORY §1.2).</summary>
public enum ProductKind
{
    /// <summary>Bought and sold; has stock.</summary>
    StockItem = 0,

    /// <summary>No stock (labour, delivery fee…).</summary>
    Service = 1,

    /// <summary>Stock item used in recipes; normally not sold directly.</summary>
    Ingredient = 2,

    /// <summary>Selling it takes the components from stock, not the kit.</summary>
    Kit = 3,

    /// <summary>A dish: selling it takes the recipe ingredients from stock.</summary>
    Composite = 4,
}

public enum StockTracking
{
    None = 0,
    Lot = 1,
    Serial = 2,
}

/// <summary>Which lot goes out first.</summary>
public enum LotPolicy
{
    /// <summary>First expiry, first out.</summary>
    Fefo = 0,
    Fifo = 1,
    Lifo = 2,
}

public enum SerialKind
{
    Serial = 0,
    Mac = 1,
    Both = 2,
}

/// <summary>Where restaurant orders for a product are prepared and printed.</summary>
public enum ProductionZone
{
    None = 0,
    Kitchen = 1,
    Bar = 2,
}

public enum UnitKind
{
    Count = 0,
    Weight = 1,
    Volume = 2,
    Length = 3,
    Area = 4,
    Time = 5,
}

/// <summary>A unit of measure (un, kg, L, cx…). Quantities are decimals everywhere.</summary>
public sealed class Unit : Entity
{
    private Unit()
    {
    }

    public Unit(string name, string symbol, UnitKind kind, int decimals)
    {
        Rename(name, symbol);
        Kind = kind;
        Decimals = decimals;
        IsActive = true;
    }

    public string Name { get; private set; } = string.Empty;

    public string Symbol { get; private set; } = string.Empty;

    public UnitKind Kind { get; set; }

    /// <summary>Decimals allowed in quantities (0 for pieces, 3 for kg).</summary>
    public int Decimals { get; set; }

    public bool IsActive { get; set; }

    public void Rename(string name, string symbol)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        Name = name.Trim();
        Symbol = symbol.Trim();
    }
}

/// <summary>1 <see cref="FromUnitId"/> = <see cref="Factor"/> <see cref="ToUnitId"/>; global, or for one product (a box of 12).</summary>
public sealed class UnitConversion : Entity
{
    private UnitConversion()
    {
    }

    public UnitConversion(Guid? productId, Guid fromUnitId, Guid toUnitId, decimal factor)
    {
        ProductId = productId;
        FromUnitId = fromUnitId;
        ToUnitId = toUnitId;
        Factor = factor;
    }

    public Guid? ProductId { get; private set; }

    public Guid FromUnitId { get; private set; }

    public Guid ToUnitId { get; private set; }

    public decimal Factor { get; set; }
}

/// <summary>Product category (a tree). Only products: accounting types live in accounting (fixes P10).</summary>
public sealed class Category : Entity
{
    private Category()
    {
    }

    public Category(string name, Guid? parentId)
    {
        Rename(name);
        ParentId = parentId;
        IsActive = true;
        ShowOnPos = true;
    }

    public Guid? ParentId { get; set; }

    public string Name { get; private set; } = string.Empty;

    public bool ShowOnPos { get; set; }

    public ProductionZone ProductionZone { get; set; }

    /// <summary>Tax suggested for new products in this category.</summary>
    public Guid? DefaultTaxCodeId { get; set; }

    public int Sort { get; set; }

    public bool IsActive { get; set; }

    public void Rename(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }
}

/// <summary>Anything that can be sold, bought or used (PRODUCTS-INVENTORY §3.2).</summary>
public sealed class Product : Entity
{
    private Product()
    {
    }

    public Product(ProductKind kind, string code, string name, Guid baseUnitId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        Kind = kind;
        Code = code.Trim();
        Rename(name);
        BaseUnitId = baseUnitId;
        IsActive = true;
        ShowOnPos = kind is not ProductKind.Ingredient;
        TrackStock = HasOwnStock(kind);
    }

    public ProductKind Kind { get; set; }

    /// <summary>Code / SKU, unique (from the "product" series or typed).</summary>
    public string Code { get; set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; set; }

    public Guid? CategoryId { get; set; }

    public string? Brand { get; set; }

    // ---- units ------------------------------------------------------------------------------

    /// <summary>Unit stock is kept in; all movements are in this unit.</summary>
    public Guid BaseUnitId { get; set; }

    public Guid? SaleUnitId { get; set; }

    public Guid? PurchaseUnitId { get; set; }

    // ---- sales & purchase -------------------------------------------------------------------

    public decimal SalePrice { get; set; }

    public bool PriceIncludesTax { get; set; } = true;

    /// <summary>Latest purchase cost (the stock value uses the moving average per warehouse).</summary>
    public decimal CostPrice { get; set; }

    public bool ShowOnPos { get; set; }

    /// <summary>Optional POS button colour (#RRGGBB).</summary>
    public string? PosColor { get; set; }

    // ---- stock ------------------------------------------------------------------------------

    public bool TrackStock { get; set; }

    public bool AllowNegative { get; set; }

    public StockTracking Tracking { get; set; }

    public LotPolicy LotPolicy { get; set; }

    public int? ExpiryAlertDays { get; set; }

    public SerialKind SerialKind { get; set; }

    public int? WarrantyDays { get; set; }

    // ---- restaurant -------------------------------------------------------------------------

    /// <summary>None = use the category's zone.</summary>
    public ProductionZone ProductionZone { get; set; }

    public int? PrepMinutes { get; set; }

    public bool IsActive { get; set; }

    public void Rename(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }

    /// <summary>Kinds whose own quantity is kept in stock (kits and dishes move their components).</summary>
    public static bool HasOwnStock(ProductKind kind) => kind is ProductKind.StockItem or ProductKind.Ingredient;
}

/// <summary>A tax of a product (a product can have several, fixes P8).</summary>
public sealed class ProductTax : Entity
{
    private ProductTax()
    {
    }

    public ProductTax(Guid productId, Guid taxCodeId)
    {
        ProductId = productId;
        TaxCodeId = taxCodeId;
    }

    public Guid ProductId { get; private set; }

    public Guid TaxCodeId { get; private set; }
}

/// <summary>A barcode; a product can have several (each unit, e.g. the box = 12 units).</summary>
public sealed class Barcode : Entity
{
    private Barcode()
    {
    }

    public Barcode(Guid productId, string value, Guid unitId, decimal qtyPerUnit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        ProductId = productId;
        Value = value.Trim();
        UnitId = unitId;
        QtyPerUnit = qtyPerUnit;
    }

    public Guid ProductId { get; private set; }

    /// <summary>Variant this barcode identifies (variants come with part 4).</summary>
    public Guid? VariantId { get; set; }

    public string Value { get; private set; } = string.Empty;

    public Guid UnitId { get; set; }

    /// <summary>Base units in one scan (1, or 12 for a box).</summary>
    public decimal QtyPerUnit { get; set; }
}
