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
    bool PriceIncludesTax, bool TrackStock, bool ShowOnPos, bool IsActive, string? PrimaryBarcode, int Tracking = 0, Guid BaseUnitId = default,
    decimal CostPrice = 0, IReadOnlyList<Guid>? TaxCodeIds = null, decimal OnHand = 0);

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

    /// <summary>What the POS shows: categories and products marked "show on POS", with variants and barcodes.</summary>
    /// <param name="warehouseId">The till's warehouse: each product's sellable stock there (null: no stock figures).</param>
    Task<PosCatalogDto> PosCatalogAsync(Guid? warehouseId = null, CancellationToken cancellationToken = default);

    /// <summary>Category name of each product (reports group sales by it); products without one are left out.</summary>
    Task<IReadOnlyDictionary<Guid, string>> CategoryNamesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default);
}

// ---- stock -----------------------------------------------------------------------------------

public static class StockApi
{
    /// <summary>GET stock on hand (warehouseId, q, onlyWithStock).</summary>
    public const string Stock = "/api/v1/inventory/stock";

    /// <summary>GET lots with stock of one product in one warehouse (productId, warehouseId).</summary>
    public const string Lots = "/api/v1/inventory/stock/lots";

    /// <summary>GET serial numbers in stock of one product in one warehouse.</summary>
    public const string Serials = "/api/v1/inventory/stock/serials";

    /// <summary>GET the ledger of one product (productId, warehouseId?, fromDate?, toDate?).</summary>
    public const string Movements = "/api/v1/inventory/movements";

    /// <summary>GET list / POST create + post.</summary>
    public const string Receipts = "/api/v1/inventory/receipts";

    /// <summary>GET: differences between the ledger and the balances (empty = consistent).</summary>
    public const string Check = "/api/v1/inventory/stock-check";

    public const string Adjustments = "/api/v1/inventory/adjustments";

    /// <summary>POST: void a receipt / adjustment (reverses its movements): Receipts or Adjustments + "/{id}/void".</summary>
    public static string Void(string documents, Guid id) => $"{documents}/{id}/void";
}

public static class StockPermissions
{
    public const string View = "inventory.stock.view";

    /// <summary>Opening stock and stock receipts.</summary>
    public const string Receive = "inventory.stock.receive";

    /// <summary>Losses, write-offs, corrections, internal use (sensitive: may need a manager approval).</summary>
    public const string Adjust = "inventory.stock.adjust";
}

/// <param name="Lots">Number of lots with stock (lot-tracked products).</param>
public sealed record StockRow(Guid WarehouseId, string Warehouse, Guid ProductId, string ProductCode, string Product, string Unit,
    decimal QtyOnHand, decimal AvgCost, decimal Value, int Tracking, int Lots, DateOnly? NextExpiry, Guid? VariantId = null, string? Variant = null);

public sealed record LotStockDto(Guid LotId, string LotNo, DateOnly? ExpiryDate, decimal QtyOnHand);

/// <param name="Type">MovementType number; the PC translates it.</param>
public sealed record MovementDto(Guid Id, DateOnly Date, DateTime PostedAtUtc, string Warehouse, int Type, string SourceType, Guid SourceId,
    string? DocumentNumber, string? LotNo, string? Serial, decimal Qty, decimal UnitCost, decimal Balance, bool IsReversal, string? User);

/// <param name="Serials">One serial number per unit (serial-tracked products).</param>
public sealed record StockDocLine(Guid ProductId, decimal Qty, Guid UnitId, decimal? UnitCost, string? LotNo, DateOnly? ExpiryDate, IReadOnlyList<string>? Serials, Guid? VariantId = null);

/// <param name="Kind">0 opening stock, 1 receipt.</param>
public sealed record CreateReceiptRequest(Guid WarehouseId, DateOnly Date, int Kind, string? Note, IReadOnlyList<StockDocLine> Lines);

/// <param name="Kind">0 loss, 1 write-off, 2 correction (+/−), 3 internal use. Quantities are positive except corrections, where − is out.</param>
public sealed record CreateAdjustmentRequest(Guid WarehouseId, DateOnly Date, int Kind, string Reason, string? Witness, IReadOnlyList<StockDocLine> Lines);

public sealed record StockDocSummary(Guid Id, string Number, DateOnly Date, string Warehouse, int Kind, int Lines, decimal Value, string? Note, bool IsVoided, string? CreatedBy);

// ---- transfers & counts ----------------------------------------------------------------------

public static class TransferApi
{
    /// <summary>GET list / POST create (draft, or sent at once).</summary>
    public const string Transfers = "/api/v1/inventory/transfers";

    public static string Transfer(Guid id) => $"{Transfers}/{id}";

    public static string Send(Guid id) => $"{Transfers}/{id}/send";

    public static string Receive(Guid id) => $"{Transfers}/{id}/receive";

    public static string Cancel(Guid id) => $"{Transfers}/{id}/cancel";

    /// <summary>GET list / POST start a count.</summary>
    public const string Counts = "/api/v1/inventory/counts";

    public static string Count(Guid id) => $"{Counts}/{id}";

    /// <summary>PUT counted quantities.</summary>
    public static string CountLines(Guid id) => $"{Counts}/{id}/lines";

    public static string PostCount(Guid id) => $"{Counts}/{id}/post";

    public static string CancelCount(Guid id) => $"{Counts}/{id}/cancel";
}

public static class TransferPermissions
{
    public const string Transfer = "inventory.stock.transfer";

    /// <summary>Start counts and enter counted quantities (posting needs inventory.stock.adjust).</summary>
    public const string Count = "inventory.stock.count";
}

/// <param name="SendNow">Send straight away (out of the source into transit).</param>
/// <param name="ReceiveNow">Same site: send and receive in one step.</param>
public sealed record CreateTransferRequest(Guid FromWarehouseId, Guid ToWarehouseId, DateOnly Date, string? Note, IReadOnlyList<StockDocLine> Lines, bool SendNow, bool ReceiveNow);

/// <param name="Status">0 draft, 1 sent (in transit), 2 received, 3 cancelled.</param>
public sealed record TransferSummary(Guid Id, string Number, DateOnly Date, string From, string To, int Status, int Lines, string? Note, bool CanReceive,
    Guid FromWarehouseId = default, Guid ToWarehouseId = default);

public sealed record TransferLineDto(Guid Id, Guid ProductId, string Product, string Unit, decimal SentQty, decimal? ReceivedQty, string? LotNo, IReadOnlyList<string> Serials);

public sealed record TransferDto(TransferSummary Summary, IReadOnlyList<TransferLineDto> Lines);

/// <summary>What arrived per line (stock unit). Lines left out arrived in full.</summary>
/// <param name="MissingSerials">Serials that did not arrive (serial-tracked lines).</param>
public sealed record ReceiveLine(Guid LineId, decimal ReceivedQty, IReadOnlyList<string>? MissingSerials);

public sealed record ReceiveTransferRequest(IReadOnlyList<ReceiveLine> Lines);

/// <param name="CategoryId">Count only this category (with its sub-categories); null = whole warehouse.</param>
public sealed record StartCountRequest(Guid WarehouseId, DateOnly Date, Guid? CategoryId, string? Note);

/// <param name="Status">0 counting, 1 posted, 2 cancelled.</param>
public sealed record CountSummary(Guid Id, string Number, DateOnly Date, string Warehouse, int Status, int Lines, int Counted, int Differences, string? Note,
    Guid WarehouseId = default);

public sealed record CountLineDto(Guid Id, Guid ProductId, string ProductCode, string Product, string Unit, string? LotNo, decimal SystemQty, decimal? CountedQty, int Tracking, string? Variant = null);

public sealed record CountDto(CountSummary Summary, IReadOnlyList<CountLineDto> Lines);

public sealed record CountedQty(Guid LineId, decimal? Qty);

public sealed record SaveCountRequest(IReadOnlyList<CountedQty> Lines);

// ---- composition: variants, options, kits, recipes -----------------------------------------------

public static class CompositionApi
{
    /// <summary>GET everything a product is made of / offers.</summary>
    public static string Composition(Guid productId) => $"/api/v1/inventory/products/{productId}/composition";

    /// <summary>PUT attributes; the variants (combinations) are generated.</summary>
    public static string Variants(Guid productId) => $"/api/v1/inventory/products/{productId}/variants";

    public static string Options(Guid productId) => $"/api/v1/inventory/products/{productId}/options";

    public static string Kit(Guid productId) => $"/api/v1/inventory/products/{productId}/kit";

    /// <summary>POST: save the draft recipe (a new version when the last one is approved).</summary>
    public static string Recipes(Guid productId) => $"/api/v1/inventory/products/{productId}/recipes";

    public static string ApproveRecipe(Guid recipeId) => $"/api/v1/inventory/recipes/{recipeId}/approve";

    /// <summary>POST a sale line → what it takes from stock.</summary>
    public const string Resolve = "/api/v1/inventory/resolve";

    /// <summary>POST a sale line → sellable quantity per warehouse (POS warehouse picker, §3.7).</summary>
    public const string Availability = "/api/v1/inventory/availability";
}

public sealed record AttributeDto(string Name, IReadOnlyList<string> Values);

public sealed record VariantDto(Guid Id, string Code, string Label, decimal? SalePrice, decimal? CostPrice, bool IsActive);

/// <summary>Attributes define the combinations; variant edits (code, price, active) are matched by label.</summary>
public sealed record SaveVariantsRequest(IReadOnlyList<AttributeDto> Attributes, IReadOnlyList<VariantDto> Variants);

public sealed record OptionChoiceDto(Guid? Id, Guid ProductId, Guid? VariantId, string? Product, decimal Qty, Guid UnitId, decimal? Price, int Sort);

/// <param name="MaxChoices">0 = no limit.</param>
public sealed record OptionGroupDto(Guid? Id, string Name, bool Required, int MinChoices, int MaxChoices, int Sort, IReadOnlyList<OptionChoiceDto> Choices);

public sealed record SaveOptionsRequest(IReadOnlyList<OptionGroupDto> Groups);

public sealed record KitComponentDto(Guid ProductId, Guid? VariantId, string? Product, decimal Qty, Guid UnitId);

public sealed record SaveKitRequest(IReadOnlyList<KitComponentDto> Components);

public sealed record RecipeAlternativeDto(Guid? Id, Guid ProductId, string? Product, decimal Qty, Guid UnitId);

public sealed record RecipeLineDto(Guid? Id, Guid ProductId, Guid? VariantId, string? Product, decimal Qty, Guid UnitId, decimal LossPct, IReadOnlyList<RecipeAlternativeDto> Alternatives);

/// <param name="Status">0 draft, 1 approved, 2 retired.</param>
public sealed record RecipeDto(Guid Id, Guid? VariantId, int Version, int Status, decimal YieldQty, Guid YieldUnitId, string? Note, IReadOnlyList<RecipeLineDto> Lines);

public sealed record SaveRecipeRequest(Guid? VariantId, decimal YieldQty, Guid YieldUnitId, string? Note, IReadOnlyList<RecipeLineDto> Lines);

public sealed record CompositionDto(
    IReadOnlyList<AttributeDto> Attributes,
    IReadOnlyList<VariantDto> Variants,
    IReadOnlyList<OptionGroupDto> OptionGroups,
    IReadOnlyList<KitComponentDto> KitComponents,
    IReadOnlyList<RecipeDto> Recipes);

// ---- resolver & availability ------------------------------------------------------------------

public sealed record ChosenOption(Guid ChoiceId, decimal Qty = 1);

/// <summary>Use an alternative ingredient instead of a recipe line.</summary>
public sealed record Substitution(Guid RecipeLineId, Guid AlternativeId);

/// <summary>A line as sold: product (and variant), quantity in its stock / sale unit, chosen options and substitutions.</summary>
public sealed record SaleLineRequest(Guid ProductId, Guid? VariantId, decimal Qty, IReadOnlyList<ChosenOption>? Options = null, IReadOnlyList<Substitution>? Substitutions = null);

/// <summary>One stock item a line uses, in that item's stock unit.</summary>
public sealed record ConsumptionDto(Guid ProductId, Guid? VariantId, string Product, decimal Qty, string Unit);

public sealed record ResolveResult(bool Success, string? ErrorCode, string? ErrorMessage, IReadOnlyList<ConsumptionDto> Consumptions);

/// <param name="WarehouseIds">Null = every warehouse of the user that allows sales.</param>
/// <param name="BranchId">Orders the warehouses as the POS tries them: the zone source of the product, the user's default, then the others.</param>
/// <param name="PreferredWarehouseId">The till's warehouse: tried right after the zone source (before the user's default).</param>
public sealed record AvailabilityRequest(SaleLineRequest Line, IReadOnlyList<Guid>? WarehouseIds, Guid? BranchId = null, Guid? PreferredWarehouseId = null);

/// <param name="SellableQty">How many of the line could be sold here (null = no stock limit).</param>
/// <param name="LimitingProduct">The component that runs out first, e.g. "Mozzarella".</param>
public sealed record WarehouseAvailability(Guid WarehouseId, string Warehouse, decimal? SellableQty, bool Sufficient,
    string? LimitingProduct, decimal? LimitingHave, decimal? LimitingNeed, string? LimitingUnit);

// ---- prints ------------------------------------------------------------------------------------

/// <summary>Inventory prints, rendered by the Hub (PDF + page images, like every document).</summary>
public static class InventoryPrintApi
{
    /// <summary>GET ?warehouseId=&amp;q= — stock on hand, valued.</summary>
    public const string StockList = "/api/v1/inventory/print/stock";

    public static string Receipt(Guid id) => $"/api/v1/inventory/print/receipts/{id}";

    public static string Adjustment(Guid id) => $"/api/v1/inventory/print/adjustments/{id}";

    public static string Transfer(Guid id) => $"/api/v1/inventory/print/transfers/{id}";

    /// <summary>?blind=true: the sheet to count with (no system quantities).</summary>
    public static string Count(Guid id, bool blind) => $"/api/v1/inventory/print/counts/{id}?blind={(blind ? "true" : "false")}";

    /// <summary>POST <see cref="PrintLabelsRequest"/>.</summary>
    public const string Labels = "/api/v1/inventory/print/labels";
}

/// <summary>Copies of the label of one product or variant.</summary>
public sealed record LabelLine(Guid ProductId, Guid? VariantId, int Copies);

public sealed record PrintLabelsRequest(IReadOnlyList<LabelLine> Lines);

// ---- stock rules, low stock, zone sources ------------------------------------------------------

public static class StockRuleApi
{
    /// <summary>GET / PUT the min / max / reorder rules of a product.</summary>
    public static string Rules(Guid productId) => $"/api/v1/inventory/products/{productId}/stock-rules";

    /// <summary>GET ?warehouseId= — products below their minimum, with a suggested reorder quantity.</summary>
    public const string LowStock = "/api/v1/inventory/low-stock";

    /// <summary>GET all / PUT one branch's kitchen and bar source warehouses.</summary>
    public const string ZoneSources = "/api/v1/inventory/zone-sources";
}

/// <param name="VariantId">Null = every variant.</param>
/// <param name="WarehouseId">Null = every warehouse.</param>
public sealed record StockRuleDto(Guid? VariantId, Guid? WarehouseId, decimal MinQty, decimal? MaxQty, decimal? ReorderQty);

public sealed record SaveStockRulesRequest(IReadOnlyList<StockRuleDto> Rules);

/// <param name="SuggestedQty">Reorder quantity, else up to max, else up to min.</param>
public sealed record LowStockRow(Guid WarehouseId, string Warehouse, Guid ProductId, string ProductCode, string Product, Guid? VariantId, string? Variant,
    string Unit, decimal QtyOnHand, decimal MinQty, decimal? MaxQty, decimal SuggestedQty);

/// <summary>A branch's source warehouses per production zone (null = not set: the default warehouse is used).</summary>
public sealed record ZoneSourcesDto(Guid BranchId, Guid? KitchenWarehouseId, Guid? BarWarehouseId);

// ---- for other modules: pricing and stock for sales ------------------------------------------

/// <summary>What a sale line costs and how it is taxed, before discounts (prices in the product's sale unit).</summary>
/// <param name="UnitPrice">Product (or variant) price plus the price of the chosen options.</param>
/// <param name="CostPrice">Average cost in the warehouse (falls back to the product cost price).</param>
/// <param name="OptionsPrice">The part of <see cref="UnitPrice"/> that comes from the chosen options.</param>
public sealed record ProductPricing(Guid ProductId, Guid? VariantId, string Code, string Name, int Kind, decimal UnitPrice, bool PriceIncludesTax,
    IReadOnlyList<Guid> TaxCodeIds, Guid UnitId, decimal CostPrice, bool TrackStock, bool IsActive, decimal OptionsPrice = 0, int Zone = 0, int? PrepMinutes = null);

/// <summary>One sale line to take from stock (the resolver expands options, kits and recipes).</summary>
public sealed record SaleStockLine(Guid SourceLineId, Guid WarehouseId, SaleLineRequest Line);

/// <param name="Internal">Internal consumption instead of a sale (another movement type).</param>
/// <param name="NegativeApprovalId">Manager approval that lets untracked stock go below zero.</param>
public sealed record SaleStockRequest(string SourceType, Guid SourceId, DateOnly Date, bool Internal, IReadOnlyList<SaleStockLine> Lines, Guid? NegativeApprovalId = null);

/// <summary>A returned quantity of an original sale line.</summary>
public sealed record ReturnStockLine(Guid OriginalLineId, Guid ReturnLineId, decimal Fraction);

/// <param name="UnitCost">Cost per document unit (<paramref name="UnitId"/>), net of discount and VAT.</param>
public sealed record ReceiveStockLine(Guid SourceLineId, Guid ProductId, Guid? VariantId, decimal Qty, Guid UnitId, decimal UnitCost, string? LotNo = null,
    DateOnly? ExpiryDate = null, IReadOnlyList<string>? Serials = null);

public sealed record ReceiveStockRequest(string SourceType, Guid SourceId, Guid WarehouseId, DateOnly BusinessDate, IReadOnlyList<ReceiveStockLine> Lines,
    string? Note = null);

/// <param name="CostByLine">Cost of goods per source line (positive), at the average cost when it left.</param>
/// <summary>What a source (e.g. one restaurant line) took from stock, net of what came back.</summary>
public sealed record IssuedStockDto(Guid ProductId, string Code, string Name, Guid WarehouseId, decimal Qty, string Unit);

/// <summary>
/// Kitchen ingredient substitute: <paramref name="Qty"/> of <paramref name="FromProductId"/> goes back to stock and the same
/// quantity of <paramref name="ToProductId"/> is taken instead, on the same source (a later void reverses both).
/// </summary>
public sealed record SubstituteStockRequest(string SourceType, Guid SourceId, Guid SourceLineId, DateOnly Date, Guid FromProductId, Guid ToProductId, decimal Qty,
    Guid? NegativeApprovalId = null);

public sealed record SaleStockResult(bool Success, string? ErrorCode, string? ErrorMessage, IReadOnlyDictionary<Guid, decimal> CostByLine)
{
    public static SaleStockResult Fail(string code, string message) => new(false, code, message, new Dictionary<Guid, decimal>());
}

/// <summary>
/// Stock for sales documents (Sales module). Writes through the stock ledger in the caller's unit of
/// work; the caller saves inside its transaction.
/// </summary>
public interface IStockGateway
{
    Task<ProductPricing?> PricingAsync(Guid productId, Guid? variantId, IReadOnlyList<ChosenOption>? options, Guid warehouseId, CancellationToken cancellationToken = default);

    /// <summary>The branch's active warehouses that allow sales, in their sort order (the first is the default for a new till).</summary>
    Task<IReadOnlyList<Guid>> SellingWarehousesAsync(Guid branchId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The branch's default selling warehouse; when the branch has none yet (a branch added after the
    /// server started), its "Store" warehouse is created first. Saved at once.
    /// </summary>
    Task<Guid> EnsureSellingWarehouseAsync(Guid branchId, string branchCode, string branchName, CancellationToken cancellationToken = default);

    /// <summary>Takes the lines from stock (options, kits, recipes resolved); cost per line comes back.</summary>
    Task<SaleStockResult> IssueAsync(SaleStockRequest request, CancellationToken cancellationToken = default);

    /// <summary>Undoes a whole document: the exact movements are reversed (same lots, serials, cost).</summary>
    Task<SaleStockResult> ReverseAsync(string sourceType, Guid sourceId, DateOnly businessDate, CancellationToken cancellationToken = default);

    /// <summary>What a source took from stock (ingredients of a dish, the item itself), net of returns and substitutes.</summary>
    Task<IReadOnlyList<IssuedStockDto>> IssuedAsync(string sourceType, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Swaps an ingredient on a source (kitchen substitute); the cost of the source line moves by the difference.</summary>
    Task<SaleStockResult> SubstituteAsync(SubstituteStockRequest request, CancellationToken cancellationToken = default);

    /// <summary>Goods received from a supplier (the only purchase stock-in): document units converted to base units, lots / serials captured.</summary>
    Task<SaleStockResult> ReceiveAsync(ReceiveStockRequest request, CancellationToken cancellationToken = default);

    /// <summary>Returns part of a document: each original line comes back by the given fraction, same lots and cost.</summary>
    Task<SaleStockResult> ReturnAsync(string originalSourceType, Guid originalSourceId, string returnSourceType, Guid returnId, DateOnly businessDate,
        IReadOnlyList<ReturnStockLine> lines, CancellationToken cancellationToken = default);
}

// ---- POS catalogue -----------------------------------------------------------------------------

public sealed record PosCategoryDto(Guid Id, string Name, Guid? ParentId, int Sort);

/// <param name="Price">Product price (the Sales module applies branch prices before sending it to the till).</param>
public sealed record PosVariantDto(Guid Id, string Code, string Label, decimal Price);

/// <param name="Qty">Base units per scan (1, or 12 for a box barcode).</param>
public sealed record PosBarcodeDto(string Value, Guid? VariantId, decimal Qty);

/// <param name="Stock">What the active warehouse can sell now (as the ERP SaaS product card): own stock; a dish = servings its
/// ingredients allow; a kit = the scarcest component; null = no warehouse or no stock kept (service).</param>
/// <param name="AffectsStock">False for kits and products marked "does not affect stock" (tag on the card).</param>
/// <param name="AllowNegative">May be sold below zero without a manager.</param>
/// <param name="NeverNegative">Batch / serial product: never sold below zero, not even with a manager.</param>
public sealed record PosProductDto(Guid Id, string Code, string Name, Guid? CategoryId, int Kind, decimal Price, bool PriceIncludesTax, string? PosColor,
    bool TrackStock, bool HasOptions, IReadOnlyList<PosVariantDto> Variants, IReadOnlyList<PosBarcodeDto> Barcodes,
    string? Unit = null, decimal? Stock = null, bool AffectsStock = true, bool AllowNegative = false, bool NeverNegative = false,
    int OptionsCount = 0, int IngredientsCount = 0, int VariantsCount = 0);

public sealed record PosCatalogDto(IReadOnlyList<PosCategoryDto> Categories, IReadOnlyList<PosProductDto> Products);

// ---- kitchen production (Phase 5 module 12) ----------------------------------------------------------

public static class ProductionApi
{
    /// <summary>GET ?from=&amp;to=&amp;status= ; POST <see cref="CreateProductionOrderRequest"/>.</summary>
    public const string Orders = "/api/v1/kitchen/production";

    public static string Order(Guid id) => $"/api/v1/kitchen/production/{id}";

    public static string Start(Guid id) => $"/api/v1/kitchen/production/{id}/start";

    public static string Complete(Guid id) => $"/api/v1/kitchen/production/{id}/complete";

    public static string Cancel(Guid id) => $"/api/v1/kitchen/production/{id}/cancel";

    public static string Sheet(Guid id) => $"/api/v1/kitchen/production/{id}/sheet";

    /// <summary>GET ?date= ; PUT <see cref="SaveProductionPlanRequest"/> (replaces the plan of that day and warehouse).</summary>
    public const string Plans = "/api/v1/kitchen/plans";

    public static string CreateOrders(Guid planId) => $"/api/v1/kitchen/plans/{planId}/orders";

    /// <summary>GET ?from=&amp;to= → production summary per item (A4 with print=true).</summary>
    public const string Report = "/api/v1/kitchen/report";
}

public static class ProductionPermissions
{
    public const string Manage = "kitchen.production";
}

public sealed record CreateProductionOrderRequest(Guid ProductId, Guid? VariantId, decimal Qty, Guid WarehouseId, DateOnly? Date, string? Note);

public sealed record CompleteProductionRequest(decimal ProducedQty, string? LotNo, DateOnly? ExpiryDate);

/// <param name="Qty">Base units of the ingredient for this order.</param>
public sealed record ProductionIngredientDto(Guid ProductId, string Code, string Name, decimal Qty, string Unit, decimal OnHand);

/// <param name="Status">0 planned, 1 started, 2 completed, 3 cancelled.</param>
public sealed record ProductionOrderDto(Guid Id, string Number, Guid ProductId, string Product, string Unit, decimal PlannedQty, decimal ProducedQty, Guid WarehouseId,
    string Warehouse, DateOnly Date, int Status, decimal IngredientCost, decimal UnitCost, string? LotNo, DateOnly? ExpiryDate, string? Note,
    IReadOnlyList<ProductionIngredientDto> Ingredients);

public sealed record ProductionPlanLineDto(Guid ProductId, string Product, decimal PerGuest, decimal Extra, decimal Qty);

public sealed record ProductionPlanDto(Guid Id, DateOnly Date, Guid WarehouseId, int ExpectedGuests, string? Note, IReadOnlyList<ProductionPlanLineDto> Lines,
    int OrdersCreated);

public sealed record SavePlanLine(Guid ProductId, decimal PerGuest, decimal Extra);

public sealed record SaveProductionPlanRequest(DateOnly Date, Guid WarehouseId, int ExpectedGuests, string? Note, IReadOnlyList<SavePlanLine> Lines);

// ---- daily specials (erp-saas "Daily Specials") -----------------------------------------------

public static class DailySpecialApi
{
    /// <summary>GET ?from=&amp;to= ; POST <see cref="CreateSpecialRequest"/> (from a dish) ; specials of a week or a day.</summary>
    public const string Specials = "/api/v1/kitchen/specials";

    /// <summary>POST <see cref="CreateOnTheSpotRequest"/>: a dish made up for a guest, with its ingredients.</summary>
    public const string OnTheSpot = "/api/v1/kitchen/specials/on-the-spot";

    public static string Cancel(Guid id) => $"/api/v1/kitchen/specials/{id}/cancel";

    /// <summary>The POS category the day's specials appear under (first on the product bar).</summary>
    public static readonly Guid CategoryId = new("5bec1a10-0000-4000-8000-000000000001");
}

public sealed record CreateSpecialRequest(DateOnly Date, Guid SourceProductId, decimal Price, decimal PlannedQty, string? Note);

public sealed record SpecialIngredient(Guid ProductId, decimal Qty, Guid UnitId);

/// <param name="TaxCodeIds">VAT of the dish (usually the standard rate).</param>
public sealed record CreateOnTheSpotRequest(DateOnly Date, string Name, decimal Price, decimal PlannedQty, Guid BaseUnitId, Guid? CategoryId, int ProductionZone,
    IReadOnlyList<Guid> TaxCodeIds, IReadOnlyList<SpecialIngredient> Ingredients, string? Note);

/// <param name="Kind">0 from a menu dish, 1 made up on the spot.</param>
/// <param name="Status">0 active, 1 cancelled.</param>
public sealed record DailySpecialDto(Guid Id, DateOnly Date, Guid ProductId, string Name, string? Source, int Kind, decimal Price, decimal PlannedQty, int Status,
    string? Note);

// ---- buffet events (erp-saas "Buffet Events") -------------------------------------------------

public static class BuffetApi
{
    /// <summary>GET ?from=&amp;to= ; POST <see cref="SaveBuffetRequest"/> (new draft).</summary>
    public const string Events = "/api/v1/kitchen/buffets";

    /// <summary>GET one event ; PUT <see cref="SaveBuffetRequest"/> (a draft only).</summary>
    public static string Event(Guid id) => $"/api/v1/kitchen/buffets/{id}";

    public static string Prepare(Guid id) => $"/api/v1/kitchen/buffets/{id}/prepare";

    /// <summary>POST <see cref="CloseBuffetRequest"/>.</summary>
    public static string Close(Guid id) => $"/api/v1/kitchen/buffets/{id}/close";

    public static string Cancel(Guid id) => $"/api/v1/kitchen/buffets/{id}/cancel";
}

/// <param name="PerCover">Quantity per cover; 0 = use <paramref name="Qty"/>.</param>
public sealed record SaveBuffetLine(Guid ProductId, decimal PerCover, decimal Qty);

public sealed record SaveBuffetRequest(DateOnly Date, string? MealService, Guid WarehouseId, int Covers, decimal PricePerCover, string? Note,
    IReadOnlyList<SaveBuffetLine> Lines);

public sealed record CloseBuffetLine(Guid LineId, decimal Used, decimal Leftover, decimal Waste);

public sealed record CloseBuffetRequest(IReadOnlyList<CloseBuffetLine> Lines, string? FoodSafetyNote);

/// <param name="Made">True when the line is made through a production order (approved recipe); false = served from stock as it is.</param>
public sealed record BuffetLineDto(Guid Id, Guid ProductId, string Product, string Unit, decimal PerCover, decimal PlannedQty, bool Made, bool IsPrepared,
    decimal UsedQty, decimal LeftoverQty, decimal WasteQty);

/// <param name="Status">0 draft, 1 prepared, 2 completed, 3 cancelled.</param>
public sealed record BuffetDto(Guid Id, string Number, DateOnly Date, string? MealService, Guid WarehouseId, string Warehouse, int Covers, decimal PricePerCover,
    int Status, string? Note, string? FoodSafetyNote, IReadOnlyList<BuffetLineDto> Lines);

// ---- kitchen cost control (erp-saas "Cost Control") -------------------------------------------

public static class CostControlApi
{
    /// <summary>GET ?search=&amp;alertsOnly= → <see cref="DishCostDto"/> per dish with an approved recipe.</summary>
    public const string Dishes = "/api/v1/kitchen/cost-control";
}

/// <summary>Food-cost bands (erp-saas): ≤ 28 % excellent, 29–32 good, 33–36 good−, 37–41 bad, over 41 very bad.</summary>
public static class FoodCostBands
{
    public const int Excellent = 0;
    public const int Good = 1;
    public const int GoodMinus = 2;
    public const int Bad = 3;
    public const int VeryBad = 4;

    public static int Of(decimal pct) => pct switch
    {
        <= 28.99m => Excellent,
        <= 32.99m => Good,
        <= 36.99m => GoodMinus,
        <= 41m => Bad,
        _ => VeryBad,
    };

    /// <summary>Bad and very bad bands raise an alert.</summary>
    public static bool IsAlert(int band) => band >= Bad;
}

/// <param name="NetPrice">Sale price without VAT (what the food cost is measured against).</param>
/// <param name="PortionCost">Recipe cost of one unit of the dish: ingredients with their loss, at average stock cost.</param>
/// <param name="ActualUnitCost">Unit cost of the latest completed production order (null when never produced).</param>
/// <param name="Band">Band of the expected food cost; ActualBand the band of the actual cost.</param>
public sealed record DishCostDto(Guid ProductId, string Code, string Name, int RecipeVersion, decimal SalePrice, decimal NetPrice, decimal PortionCost,
    decimal FoodCostPct, int Band, decimal? ActualUnitCost, decimal? ActualPct, int? ActualBand, bool IsAlert);

public sealed record ProductionReportRowDto(Guid ProductId, string Product, int Orders, decimal Planned, decimal Produced, decimal Cost, decimal UnitCost, decimal YieldPct);
