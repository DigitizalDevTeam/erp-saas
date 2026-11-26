namespace ErpPos.Inventory.Contracts;

public static class InventoryApi
{
    /// <summary>GET list (q, categoryId, kind, includeInactive) / POST create.</summary>
    public const string Products = "/api/v1/inventory/products";

    public static string Product(Guid id) => $"{Products}/{id}";

    /// <summary>GET a product by any of its barcodes (POS scan).</summary>
    public const string ProductByBarcode = "/api/v1/inventory/products/barcode/{value}";

    public const string Units = "/api/v1/inventory/units";
    public const string Conversions = "/api/v1/inventory/unit-conversions";
    public const string Categories = "/api/v1/inventory/categories";
    public const string Warehouses = "/api/v1/inventory/warehouses";
    public const string Bins = "/api/v1/inventory/bins";

    /// <summary>GET/PUT warehouses of one user: + "/{userId}".</summary>
    public const string UserWarehouses = "/api/v1/inventory/user-warehouses";

    /// <summary>GET the logged-in user's warehouses (what pickers offer).</summary>
    public const string MyWarehouses = "/api/v1/inventory/my-warehouses";
}

public static class InventoryPermissions
{
    public const string ProductsView = "inventory.products.view";
    public const string ProductsManage = "inventory.products.manage";

    /// <summary>Units, categories, warehouses, bins and who may use which warehouse.</summary>
    public const string Setup = "inventory.setup.manage";
}

// ---- units & categories ----------------------------------------------------------------------

/// <param name="Kind">0 count, 1 weight, 2 volume, 3 length, 4 area, 5 time.</param>
public sealed record UnitDto(Guid Id, string Name, string Symbol, int Kind, int Decimals, bool IsActive);

public sealed record SaveUnitRequest(string Name, string Symbol, int Kind, int Decimals, bool IsActive);

/// <summary>1 From = Factor To; global when <see cref="ProductId"/> is null.</summary>
public sealed record UnitConversionDto(Guid Id, Guid? ProductId, Guid FromUnitId, string FromSymbol, Guid ToUnitId, string ToSymbol, decimal Factor);

public sealed record SaveUnitConversionRequest(Guid? ProductId, Guid FromUnitId, Guid ToUnitId, decimal Factor);

/// <param name="ProductionZone">0 none, 1 kitchen, 2 bar.</param>
/// <param name="Path">"Drinks › Soft drinks" (for lists and pickers).</param>
public sealed record CategoryDto(Guid Id, Guid? ParentId, string Name, string Path, bool ShowOnPos, int ProductionZone, Guid? DefaultTaxCodeId, int Sort, bool IsActive, int Products);

public sealed record SaveCategoryRequest(Guid? ParentId, string Name, bool ShowOnPos, int ProductionZone, Guid? DefaultTaxCodeId, int Sort, bool IsActive);

// ---- warehouses & access ---------------------------------------------------------------------

/// <param name="Kind">0 store, 1 kitchen, 2 bar, 3 central, 4 transit.</param>
public sealed record WarehouseDto(Guid Id, string Code, string Name, Guid? BranchId, string? BranchName, int Kind, string? Address,
    bool AllowSales, bool? AllowNegative, int Sort, bool IsActive);

public sealed record SaveWarehouseRequest(string Code, string Name, Guid? BranchId, int Kind, string? Address, bool AllowSales, bool? AllowNegative, int Sort, bool IsActive);

public sealed record BinDto(Guid Id, Guid WarehouseId, string Code, string? Description);

public sealed record SaveBinRequest(Guid WarehouseId, string Code, string? Description);

public sealed record UserWarehouseDto(Guid WarehouseId, string WarehouseName, Guid? BranchId, bool IsDefault, bool CanSell, bool CanReceive, bool CanTransfer);

/// <summary>Replaces a user's warehouse list.</summary>
public sealed record SaveUserWarehousesRequest(IReadOnlyList<UserWarehouseDto> Warehouses);

// ---- products --------------------------------------------------------------------------------

/// <param name="Kind">0 stock item, 1 service, 2 ingredient, 3 kit, 4 composite dish.</param>
public sealed record ProductSummary(Guid Id, string Code, string Name, int Kind, string? Category, string BaseUnit, decimal SalePrice,
    bool PriceIncludesTax, bool TrackStock, bool ShowOnPos, bool IsActive, string? PrimaryBarcode);

public sealed record BarcodeDto(Guid? Id, string Value, Guid UnitId, decimal QtyPerUnit);

/// <param name="Tracking">0 none, 1 lot, 2 serial.</param>
/// <param name="LotPolicy">0 FEFO, 1 FIFO, 2 LIFO.</param>
/// <param name="SerialKind">0 serial, 1 MAC, 2 both.</param>
/// <param name="ProductionZone">0 = category's zone, 1 kitchen, 2 bar.</param>
public sealed record ProductDto(
    Guid Id,
    int Kind,
    string Code,
    string Name,
    string? Description,
    Guid? CategoryId,
    string? Brand,
    Guid BaseUnitId,
    Guid? SaleUnitId,
    Guid? PurchaseUnitId,
    decimal SalePrice,
    bool PriceIncludesTax,
    decimal CostPrice,
    IReadOnlyList<Guid> TaxCodeIds,
    bool ShowOnPos,
    string? PosColor,
    bool TrackStock,
    bool AllowNegative,
    int Tracking,
    int LotPolicy,
    int? ExpiryAlertDays,
    int SerialKind,
    int? WarrantyDays,
    int ProductionZone,
    int? PrepMinutes,
    bool IsActive,
    IReadOnlyList<BarcodeDto> Barcodes);

/// <summary>Create / update. An empty <see cref="Code"/> on create takes the next "product" number.</summary>
public sealed record SaveProductRequest(
    int Kind,
    string? Code,
    string Name,
    string? Description,
    Guid? CategoryId,
    string? Brand,
    Guid BaseUnitId,
    Guid? SaleUnitId,
    Guid? PurchaseUnitId,
    decimal SalePrice,
    bool PriceIncludesTax,
    decimal CostPrice,
    IReadOnlyList<Guid> TaxCodeIds,
    bool ShowOnPos,
    string? PosColor,
    bool TrackStock,
    bool AllowNegative,
    int Tracking,
    int LotPolicy,
    int? ExpiryAlertDays,
    int SerialKind,
    int? WarrantyDays,
    int ProductionZone,
    int? PrepMinutes,
    bool IsActive,
    IReadOnlyList<BarcodeDto> Barcodes);

public sealed record InventoryResult(bool Success, string? ErrorCode, string? ErrorMessage, Guid? Id = null)
{
    public static InventoryResult Ok(Guid? id = null) => new(true, null, null, id);

    public static InventoryResult Fail(string code, string message) => new(false, code, message);
}

/// <summary>For other modules: product lookups (POS, documents, kitchen).</summary>
public interface IProductDirectory
{
    Task<ProductSummary?> FindByBarcodeAsync(string barcode, CancellationToken cancellationToken = default);
}
