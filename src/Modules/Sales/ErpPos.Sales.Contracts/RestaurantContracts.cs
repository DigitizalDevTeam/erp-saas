using ErpPos.Inventory.Contracts;

namespace ErpPos.Sales.Contracts;

/// <summary>Restaurant POS (PHASE-05, brought forward): tables, orders sent to production, table actions, kitchen screen.</summary>
public static class RestaurantApi
{
    public const string Areas = "/api/v1/restaurant/areas";
    public const string Tables = "/api/v1/restaurant/tables";

    /// <summary>PUT <see cref="SaveTableLayoutRequest"/>: positions of the tables of an area (floor designer).</summary>
    public const string Layout = "/api/v1/restaurant/tables/layout";

    public static string VoidTicket(Guid lineId) => $"/api/v1/restaurant/lines/{lineId}/void-ticket";

    /// <summary>GET ?branchId= — areas, tables and the open orders on them (this till's branch when not given).</summary>
    public const string Floor = "/api/v1/restaurant/floor";

    public static string Order(Guid id) => $"/api/v1/restaurant/orders/{id}";

    /// <summary>POST new lines to production (opens the order when needed).</summary>
    public const string Send = "/api/v1/restaurant/send";

    /// <summary>GET the kitchen / bar ticket of one send.</summary>
    public static string Ticket(Guid orderId, int round, int zone) => $"/api/v1/restaurant/orders/{orderId}/ticket?round={round}&zone={zone}";

    /// <summary>GET the pre-payment bill (consulta de mesa).</summary>
    public static string Bill(Guid orderId) => $"/api/v1/restaurant/orders/{orderId}/bill";

    public static string Update(Guid orderId) => $"/api/v1/restaurant/orders/{orderId}";

    public static string Move(Guid orderId) => $"/api/v1/restaurant/orders/{orderId}/move";

    public static string Merge(Guid orderId) => $"/api/v1/restaurant/orders/{orderId}/merge";

    public static string Split(Guid orderId) => $"/api/v1/restaurant/orders/{orderId}/split";

    public static string Cancel(Guid orderId) => $"/api/v1/restaurant/orders/{orderId}/cancel";

    /// <summary>Close table (manager / emergency): frees a table with nothing left to bill.</summary>
    public static string Close(Guid orderId) => $"/api/v1/restaurant/orders/{orderId}/close";

    public static string Pay(Guid orderId) => $"/api/v1/restaurant/orders/{orderId}/pay";

    public static string LineStatus(Guid lineId) => $"/api/v1/restaurant/lines/{lineId}/status";

    public static string VoidLine(Guid lineId) => $"/api/v1/restaurant/lines/{lineId}/void";

    /// <summary>GET what the line took from stock (its ingredients).</summary>
    public static string LineIngredients(Guid lineId) => $"/api/v1/restaurant/lines/{lineId}/ingredients";

    /// <summary>POST <see cref="SubstituteRequest"/>: use another ingredient (kitchen screen).</summary>
    public static string Substitute(Guid lineId) => $"/api/v1/restaurant/lines/{lineId}/substitute";

    /// <summary>GET ?zone= (1 kitchen, 2 bar, 0 both) — lines being prepared in this branch.</summary>
    public const string Production = "/api/v1/restaurant/production";
}

public static class RestaurantPermissions
{
    public const string LineVoid = "pos.line.void";
    public const string TableTransfer = "pos.table.transfer";

    /// <summary>Work on another waiter's table (send, pay) — or with a manager approval.</summary>
    public const string TableOthers = "pos.table.others";
    public const string ProductionScreen = "production.screen";

    /// <summary>Take payment, issue the invoice (erp-saas: Cashier / Manager; the waiter has no Pay button).</summary>
    public const string Pay = "pos.pay";

    /// <summary>Close a table that still has an order (manager / emergency).</summary>
    public const string TableClose = "pos.table.close";

    /// <summary>Move tables from one waiter's shift to another (Manage tables).</summary>
    public const string TableReassign = "pos.table.reassign";
}

public sealed record DiningAreaDto(Guid Id, Guid BranchId, string Name, int Sort, bool IsActive);

public sealed record SaveDiningAreaRequest(Guid BranchId, string Name, int Sort, bool IsActive);

/// <param name="PosX">Floor layout position (grid units); null = not placed.</param>
/// <param name="Shape">0 square, 1 round.</param>
public sealed record DiningTableDto(Guid Id, Guid AreaId, Guid BranchId, string Name, int Seats, int Sort, bool IsActive, int? PosX = null, int? PosY = null,
    int Width = 2, int Height = 2, int Shape = 0);

public sealed record SaveDiningTableRequest(Guid AreaId, string Name, int Seats, int Sort, bool IsActive);

/// <param name="Type">0 dine-in, 1 takeaway, 2 delivery, 3 kiosk.</param>
/// <param name="ReadyCount">Lines ready in the kitchen / bar, waiting to be served.</param>
public sealed record OrderSummaryDto(Guid Id, string Number, int Type, Guid? TableId, string? Table, int Guests, Guid? WaiterId, string? Waiter,
    string? CustomerName, DateTime OpenedAtUtc, decimal Total, int LineCount, int PendingCount, int ReadyCount);

public sealed record FloorTableDto(Guid Id, Guid AreaId, string Name, int Seats, IReadOnlyList<OrderSummaryDto> Orders, int? PosX = null, int? PosY = null,
    int Width = 2, int Height = 2, int Shape = 0);

/// <param name="Others">Takeaway and delivery orders (no table).</param>
public sealed record FloorDto(Guid BranchId, IReadOnlyList<DiningAreaDto> Areas, IReadOnlyList<FloorTableDto> Tables, IReadOnlyList<OrderSummaryDto> Others);

/// <param name="Status">0 pending, 1 in preparation, 2 ready, 3 served, 4 cancelled.</param>
/// <param name="Zone">0 none, 1 kitchen, 2 bar.</param>
public sealed record OrderLineDto(Guid Id, int Round, Guid ProductId, Guid? VariantId, string Description, decimal Qty, decimal UnitPrice, decimal Total,
    string? Note, int Zone, int Status, DateTime SentAtUtc, DateTime? ReadyAtUtc, int PrepMinutes, string? VoidReason);

public sealed record TableOrderDto(OrderSummaryDto Summary, string? CustomerPhone, string? Note, int Rounds, IReadOnlyList<OrderLineDto> Lines);

/// <param name="OptionsText">What the guest chose, as shown on the ticket ("Extra cheese, no onion").</param>
public sealed record SendLine(Guid ProductId, Guid? VariantId, decimal Qty, IReadOnlyList<ChosenOption>? Options = null, string? OptionsText = null,
    string? Note = null, Guid? WarehouseId = null);

/// <param name="OrderId">The check to add to; null = the table's open check (or a new one).</param>
/// <param name="Type">0 dine-in (table required), 1 takeaway, 2 delivery.</param>
/// <param name="PrepMinutes">Override of every line's prep time for this send.</param>
public sealed record SendOrderRequest(Guid? OrderId, Guid? TableId, int Type, int Guests, string? CustomerName, string? CustomerPhone,
    IReadOnlyList<SendLine> Lines, int? PrepMinutes = null, IReadOnlyList<ApprovalRef>? Approvals = null);

/// <param name="Zones">Production zones of the lines just sent (print a ticket for each).</param>
public sealed record RestaurantResult(bool Success, string? ErrorCode, string? ErrorMessage, Guid? OrderId = null, int Round = 0,
    IReadOnlyList<int>? Zones = null, string? ApprovalAction = null)
{
    public static RestaurantResult Fail(string code, string message) => new(false, code, message);

    public static RestaurantResult Ok(Guid orderId, int round = 0, IReadOnlyList<int>? zones = null) => new(true, null, null, orderId, round, zones);
}

public sealed record LineStatusRequest(int Status);

public sealed record VoidLineRequest(string Reason);

/// <summary>Kitchen: use another ingredient for a dish (the first goes back to stock, the substitute is taken instead).</summary>
public sealed record SubstituteRequest(Guid FromProductId, Guid ToProductId, decimal Qty);

public sealed record UpdateOrderRequest(int Guests, Guid? WaiterId, string? CustomerName, string? CustomerPhone, string? Note);

public sealed record MoveOrderRequest(Guid TableId);

/// <summary>Join: the open checks of another table (or one check) come into this check.</summary>
public sealed record MergeOrderRequest(Guid? FromTableId, Guid? FromOrderId);

public sealed record SplitLine(Guid LineId, decimal Qty);

/// <param name="ToOrderId">Into this existing check.</param>
/// <param name="ToTableId">Into a check on that table (its only open check, else a new one). Both null = a new check on the same table.</param>
public sealed record SplitOrderRequest(IReadOnlyList<SplitLine> Lines, Guid? ToOrderId, Guid? ToTableId);

public sealed record CancelOrderRequest(string Reason);

public sealed record PayOrderRequest(Guid ClientOrderId, int DocumentType, Guid? CustomerId, decimal CartDiscount, decimal Tip,
    IReadOnlyList<PosPaymentRequest> Payments, IReadOnlyList<ApprovalRef>? Approvals = null);

public sealed record ProductionLineDto(Guid LineId, Guid OrderId, string OrderNumber, int OrderType, string? Table, string? Waiter, string Description,
    decimal Qty, string? Note, int Zone, int Status, DateTime SentAtUtc, int PrepMinutes, DateTime? StartedAtUtc, DateTime? ReadyAtUtc);

public sealed record TableLayoutItem(Guid TableId, int PosX, int PosY, int Width, int Height, int Shape);

public sealed record SaveTableLayoutRequest(IReadOnlyList<TableLayoutItem> Tables);

// ---- restaurant reports (erp-saas "Restaurant Reports") ---------------------------------------

public static class RestaurantReportApi
{
    /// <summary>GET ?from=&amp;to=&amp;branchId= → rows of one report (<see cref="RestaurantReports"/>).</summary>
    public static string Report(string kind) => $"/api/v1/restaurant/reports/{kind}";
}

/// <summary>The reports, as in erp-saas.</summary>
public static class RestaurantReports
{
    public const string ByCategory = "category";
    public const string ByProduct = "product";
    public const string ByWaiter = "waiter";
    public const string Cancellations = "cancellations";
    public const string Discounts = "discounts";
    public const string BestSelling = "best";
    public const string GrossProfit = "profit";
    public const string CashDiscrepancies = "cash";

    public static readonly IReadOnlyList<string> All = [ByCategory, ByProduct, ByWaiter, Cancellations, Discounts, BestSelling, GrossProfit, CashDiscrepancies];
}

/// <summary>One row of a restaurant report. Amounts are net of VAT unless the report says otherwise.</summary>
/// <param name="Label">Category, product, waiter, sale or shift.</param>
/// <param name="Detail">Second column: date, reason, user, guests.</param>
/// <param name="Count">Orders / sales / lines counted in the row.</param>
/// <param name="MarginPct">Gross profit / net amount x 100 (discounts: discount / gross).</param>
public sealed record RestaurantReportRowDto(string Label, string? Detail, int Count, decimal Qty, decimal Amount, decimal Cost, decimal Profit, decimal MarginPct);
