using System.Text.Json;
using ErpPos.Inventory.Contracts;
using ErpPos.Platform.Data;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Domain;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Infrastructure;

/// <summary>
/// Restaurant POS (erp-saas <c>PosController</c> restaurant flow + <c>PosTableController</c> +
/// <c>PosProductionController</c>, PLAN §3.2a): tables and checks, send to production (new lines only,
/// stock leaves when sent, zone and prep time per line), production states, table actions (move,
/// join, split, waiter, guests), voids with approval, pre-bill and payment into a POS sale.
/// </summary>
public sealed class RestaurantService(ErpPosDbContext db, SalesSetupService setup, PosSaleService sales, IStockGateway stock, ITreasuryGateway treasury,
    IClock clock, ICurrentActor actor)
{
    public const string VoidSource = "rest_void";
    private const int DefaultPrepMinutes = 15; // erp-saas pos_default_prep_minutes

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private DateOnly Today => DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

    // ---- setup ----------------------------------------------------------------------------------

    public async Task<IReadOnlyList<DiningAreaDto>> AreasAsync(Guid? branchId, CancellationToken ct = default) =>
        await db.Set<DiningArea>().AsNoTracking().Where(a => !a.IsDeleted && (branchId == null || a.BranchId == branchId)).OrderBy(a => a.Sort).ThenBy(a => a.Name)
            .Select(a => new DiningAreaDto(a.Id, a.BranchId, a.Name, a.Sort, a.IsActive)).ToListAsync(ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<DiningTableDto>> TablesAsync(Guid? branchId, CancellationToken ct = default) =>
        await db.Set<DiningTable>().AsNoTracking().Where(t => !t.IsDeleted && (branchId == null || t.BranchId == branchId)).OrderBy(t => t.Sort).ThenBy(t => t.Name)
            .Select(t => new DiningTableDto(t.Id, t.AreaId, t.BranchId, t.Name, t.Seats, t.Sort, t.IsActive, t.PosX, t.PosY, t.Width, t.Height, t.Shape)).ToListAsync(ct).ConfigureAwait(false);

    public async Task<SalesResult> SaveAreaAsync(Guid? id, SaveDiningAreaRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Name) || r.BranchId == Guid.Empty)
        {
            return SalesResult.Fail("area.invalid", "Enter the branch and a name.");
        }

        var area = id is { } x ? await db.Set<DiningArea>().FirstOrDefaultAsync(a => a.Id == x, ct).ConfigureAwait(false) : null;
        if (id is not null && area is null)
        {
            return SalesResult.Fail("area.not_found", "Area not found.");
        }

        if (area is null)
        {
            area = new DiningArea(r.BranchId, r.Name.Trim());
            db.Add(area);
        }

        (area.BranchId, area.Name, area.Sort, area.IsActive) = (r.BranchId, r.Name.Trim(), r.Sort, r.IsActive);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SalesResult.Ok(area.Id);
    }

    public async Task<SalesResult> SaveTableAsync(Guid? id, SaveDiningTableRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var area = await db.Set<DiningArea>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == r.AreaId && !a.IsDeleted, ct).ConfigureAwait(false);
        if (area is null || string.IsNullOrWhiteSpace(r.Name) || r.Seats < 0)
        {
            return SalesResult.Fail("table.invalid", "Choose the area and enter a name.");
        }

        var name = r.Name.Trim();
        if (await db.Set<DiningTable>().AnyAsync(t => t.BranchId == area.BranchId && t.Name == name && t.Id != id && !t.IsDeleted, ct).ConfigureAwait(false))
        {
            return SalesResult.Fail("table.name_taken", "Another table of the branch has this name.");
        }

        var table = id is { } x ? await db.Set<DiningTable>().FirstOrDefaultAsync(t => t.Id == x, ct).ConfigureAwait(false) : null;
        if (id is not null && table is null)
        {
            return SalesResult.Fail("table.not_found", "Table not found.");
        }

        if (table is null)
        {
            table = new DiningTable(area.Id, area.BranchId, name, r.Seats);
            db.Add(table);
        }
        else if (!r.IsActive && await db.Set<TableOrder>().AnyAsync(o => o.TableId == table.Id && o.Status == TableOrderStatus.Open, ct).ConfigureAwait(false))
        {
            return SalesResult.Fail("table.in_use", "The table has an open order.");
        }

        (table.AreaId, table.BranchId, table.Name, table.Seats, table.Sort, table.IsActive) = (area.Id, area.BranchId, name, r.Seats, r.Sort, r.IsActive);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SalesResult.Ok(table.Id);
    }

    // ---- reading --------------------------------------------------------------------------------

    public async Task<FloorDto?> FloorAsync(Guid? branchId, UserNames names, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        var branch = branchId ?? (await setup.CurrentTillAsync(ct).ConfigureAwait(false))?.BranchId;
        if (branch is not { } b)
        {
            return null;
        }

        var areas = (await AreasAsync(b, ct).ConfigureAwait(false)).Where(a => a.IsActive).ToList();
        var tables = (await TablesAsync(b, ct).ConfigureAwait(false)).Where(t => t.IsActive).ToList();
        var orders = await SummariesAsync(db.Set<TableOrder>().Where(o => o.BranchId == b && o.Status == TableOrderStatus.Open), names, ct).ConfigureAwait(false);
        return new FloorDto(b, areas,
            tables.Select(t => new FloorTableDto(t.Id, t.AreaId, t.Name, t.Seats, orders.Where(o => o.TableId == t.Id).OrderBy(o => o.OpenedAtUtc).ToList(), t.PosX, t.PosY,
                t.Width, t.Height, t.Shape)).ToList(),
            orders.Where(o => o.TableId == null).OrderBy(o => o.OpenedAtUtc).ToList());
    }

    public async Task<TableOrderDto?> OrderAsync(Guid id, UserNames names, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        var order = await db.Set<TableOrder>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct).ConfigureAwait(false);
        if (order is null)
        {
            return null;
        }

        var summary = (await SummariesAsync(db.Set<TableOrder>().Where(o => o.Id == id), names, ct).ConfigureAwait(false)).Single();
        var lines = await db.Set<TableOrderLine>().AsNoTracking().Where(l => l.OrderId == id).OrderBy(l => l.Round).ThenBy(l => l.SentAtUtc)
            .ToListAsync(ct).ConfigureAwait(false);
        return new TableOrderDto(summary, order.CustomerPhone, order.Note, order.Rounds, lines.Select(l => new OrderLineDto(l.Id, l.Round, l.ProductId, l.VariantId,
            l.Description, l.Qty, l.UnitPrice, LineTotal(l), l.Note, l.Zone, (int)l.Status, l.SentAtUtc, l.ReadyAtUtc, l.PrepMinutes, l.VoidReason)).ToList());
    }

    /// <summary>The production screen: lines of open orders still to prepare or serve, oldest first.</summary>
    public async Task<IReadOnlyList<ProductionLineDto>> ProductionAsync(int zone, UserNames names, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        var branch = (await setup.CurrentTillAsync(ct).ConfigureAwait(false))?.BranchId;
        var rows = await (from l in db.Set<TableOrderLine>().AsNoTracking()
                          join o in db.Set<TableOrder>().AsNoTracking() on l.OrderId equals o.Id
                          where o.Status == TableOrderStatus.Open && (branch == null || o.BranchId == branch) && l.Zone > 0 && (zone == 0 || l.Zone == zone)
                                && (l.Status == OrderLineStatus.Pending || l.Status == OrderLineStatus.InPreparation || l.Status == OrderLineStatus.Ready)
                          orderby l.SentAtUtc
                          select new { l, o }).ToListAsync(ct).ConfigureAwait(false);
        var tableIds = rows.Where(x => x.o.TableId != null).Select(x => x.o.TableId!.Value).Distinct().ToList();
        var tables = await db.Set<DiningTable>().AsNoTracking().Where(t => tableIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct).ConfigureAwait(false);
        var who = await names(rows.Where(x => x.o.WaiterId != null).Select(x => x.o.WaiterId!.Value).Distinct().ToList(), ct).ConfigureAwait(false);
        return rows.Select(x => new ProductionLineDto(x.l.Id, x.o.Id, x.o.Number, (int)x.o.Type, x.o.TableId is { } t ? tables.GetValueOrDefault(t) : x.o.CustomerName,
            x.o.WaiterId is { } w ? who.GetValueOrDefault(w) : null, x.l.Description, x.l.Qty, x.l.Note, x.l.Zone, (int)x.l.Status, x.l.SentAtUtc, x.l.PrepMinutes,
            x.l.StartedAtUtc, x.l.ReadyAtUtc)).ToList();
    }

    // ---- send to production ---------------------------------------------------------------------

    public async Task<RestaurantResult> SendAsync(SendOrderRequest r, AuthorizeAction authorize, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        ArgumentNullException.ThrowIfNull(authorize);
        if (r.Lines.Count == 0 || r.Lines.Any(l => l.Qty <= 0))
        {
            return RestaurantResult.Fail("rest.empty", "Add at least one product.");
        }

        if (!Enum.IsDefined(typeof(OrderType), r.Type) || (r.Type == (int)OrderType.DineIn && r.TableId is null && r.OrderId is null))
        {
            return RestaurantResult.Fail("rest.table", "Choose a table.");
        }

        var (till, shift, error) = await TillAndShiftAsync(ct).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        var negativeApproval = r.Approvals?.FirstOrDefault(a => a.Action == SalesPermissions.NegativeStock)?.ApprovalId;
        if (negativeApproval is not null && !await authorize(SalesPermissions.NegativeStock, negativeApproval, ct).ConfigureAwait(false))
        {
            negativeApproval = null;
        }

        return await RunAsync(async () =>
        {
            var order = await OpenOrderForAsync(r, till!, shift!, ct).ConfigureAwait(false);
            if (order is null)
            {
                return RestaurantResult.Fail("rest.order", "The order is closed or the table doesn't exist.");
            }

            // Tables belong to their waiter: someone else needs the permission or a manager's approval.
            if (!await MayWorkOnAsync(order, r.Approvals, authorize, ct).ConfigureAwait(false))
            {
                return new RestaurantResult(false, "approval.required", "This table belongs to another waiter.", ApprovalAction: RestaurantPermissions.TableOthers);
            }

            var quoted = await sales.QuoteAsync(new QuoteRequest(null, order.WarehouseId,
                r.Lines.Select(l => new PosLineRequest(l.ProductId, l.VariantId, l.Qty, l.Options)).ToList()), ct).ConfigureAwait(false);
            if (quoted.Count != r.Lines.Count || quoted.Any(q => !q.IsActive))
            {
                return RestaurantResult.Fail("pos.product", "A product can't be sold (inactive or unknown).");
            }

            order.Rounds++;
            var now = clock.UtcNow.UtcDateTime;
            var zones = new HashSet<int>();
            for (var i = 0; i < r.Lines.Count; i++)
            {
                var req = r.Lines[i];
                var warehouse = req.WarehouseId ?? order.WarehouseId;
                var pricing = await stock.PricingAsync(req.ProductId, req.VariantId, req.Options, warehouse, ct).ConfigureAwait(false);
                var name = string.IsNullOrWhiteSpace(req.OptionsText) ? quoted[i].Name : $"{quoted[i].Name} ({req.OptionsText.Trim()})";
                var line = new TableOrderLine(order.Id, order.Rounds, req.ProductId, req.VariantId, name.Length > 250 ? name[..250] : name, req.Qty, warehouse, now, actor.UserId)
                {
                    UnitPrice = quoted[i].UnitPrice,
                    PriceIncludesTax = quoted[i].PriceIncludesTax,
                    TaxRate = quoted[i].TaxRatePercent,
                    Zone = pricing?.Zone ?? 0,
                    PrepMinutes = r.PrepMinutes is > 0 ? r.PrepMinutes.Value : pricing?.PrepMinutes ?? DefaultPrepMinutes,
                    Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(),
                    OptionsJson = req.Options is { Count: > 0 } ? JsonSerializer.Serialize(new { options = req.Options }, Json) : null,
                    NegativeApprovalId = negativeApproval,
                };
                line.StockLineId = line.Id;
                if (line.Zone == 0)
                {
                    (line.Status, line.ServedAtUtc) = (OrderLineStatus.Served, now); // nothing to prepare (bottled drinks, fees): served by the waiter
                }
                else
                {
                    zones.Add(line.Zone);
                }

                db.Add(line);

                // erp-saas: stock moves at production time, line by line (so lines can later move between checks).
                var issued = await stock.IssueAsync(new SaleStockRequest(PosSaleService.PerLineStock, line.Id, Today, false,
                    [new SaleStockLine(line.Id, warehouse, new SaleLineRequest(req.ProductId, req.VariantId, req.Qty, req.Options))], negativeApproval), ct).ConfigureAwait(false);
                if (!issued.Success)
                {
                    return issued.ErrorCode == "stock.short" && negativeApproval is null
                        ? new RestaurantResult(false, "approval.required", issued.ErrorMessage ?? "Not enough stock.", ApprovalAction: SalesPermissions.NegativeStock)
                        : RestaurantResult.Fail(issued.ErrorCode ?? "stock.failed", issued.ErrorMessage ?? "Stock could not be updated.");
                }

                line.CostAmount = issued.CostByLine.GetValueOrDefault(line.Id);
            }

            return RestaurantResult.Ok(order.Id, order.Rounds, zones.Order().ToList());
        }, ct).ConfigureAwait(false);
    }

    private async Task<TableOrder?> OpenOrderForAsync(SendOrderRequest r, Till till, CashSessionDto shift, CancellationToken ct)
    {
        if (r.OrderId is { } id)
        {
            return await db.Set<TableOrder>().FirstOrDefaultAsync(o => o.Id == id && o.Status == TableOrderStatus.Open, ct).ConfigureAwait(false);
        }

        if (r.TableId is { } tableId)
        {
            var table = await db.Set<DiningTable>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == tableId && t.IsActive && !t.IsDeleted && t.BranchId == till.BranchId, ct)
                .ConfigureAwait(false);
            if (table is null)
            {
                return null;
            }

            var open = await db.Set<TableOrder>().Where(o => o.TableId == tableId && o.Status == TableOrderStatus.Open).OrderBy(o => o.OpenedAtUtc).ToListAsync(ct)
                .ConfigureAwait(false);
            if (open.Count > 0)
            {
                return open[0];
            }
        }

        return await NewOrderAsync(till, shift, (OrderType)r.Type, r.TableId, r.Guests, r.CustomerName, r.CustomerPhone, actor.UserId, ct).ConfigureAwait(false);
    }

    private async Task<TableOrder> NewOrderAsync(Till till, CashSessionDto? shift, OrderType type, Guid? tableId, int guests, string? customer, string? phone, Guid? waiter,
        CancellationToken ct)
    {
        var count = await db.Set<TableOrder>().CountAsync(o => o.BranchId == till.BranchId && o.BusinessDate == Today, ct).ConfigureAwait(false);
        var order = new TableOrder(till.BranchId, till.Id, shift?.Id, till.WarehouseId ?? Guid.Empty, type, type == OrderType.DineIn ? tableId : null, Today,
            clock.UtcNow.UtcDateTime, waiter)
        {
            Number = (count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            Guests = Math.Max(guests, 0),
            CustomerName = string.IsNullOrWhiteSpace(customer) ? null : customer.Trim(),
            CustomerPhone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim(),
        };
        db.Add(order);
        return order;
    }

    // ---- production states ----------------------------------------------------------------------

    public async Task<RestaurantResult> SetLineStatusAsync(Guid lineId, LineStatusRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var line = await db.Set<TableOrderLine>().FirstOrDefaultAsync(l => l.Id == lineId, ct).ConfigureAwait(false);
        if (line is null || line.Status == OrderLineStatus.Cancelled || r.Status is < 0 or > 3)
        {
            return RestaurantResult.Fail("rest.line", "This line can't change.");
        }

        var now = clock.UtcNow.UtcDateTime;
        line.Status = (OrderLineStatus)r.Status;
        switch (line.Status)
        {
            case OrderLineStatus.InPreparation:
                line.StartedAtUtc ??= now;
                break;
            case OrderLineStatus.Ready:
                (line.StartedAtUtc, line.ReadyAtUtc) = (line.StartedAtUtc ?? now, now);
                break;
            case OrderLineStatus.Served:
                line.ServedAtUtc = now;
                break;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return RestaurantResult.Ok(line.OrderId);
    }

    // ---- voids ----------------------------------------------------------------------------------

    /// <summary>Not started yet: the stock comes back. Started, ready or served: it stays used (kitchen loss), with the reason recorded.</summary>
    public async Task<RestaurantResult> VoidLineAsync(Guid lineId, VoidLineRequest r, Guid? approvalId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Reason))
        {
            return RestaurantResult.Fail("rest.void_reason", "Enter why the line is cancelled.");
        }

        return await RunAsync(async () =>
        {
            var line = await db.Set<TableOrderLine>().FirstOrDefaultAsync(l => l.Id == lineId, ct).ConfigureAwait(false);
            var order = line is null ? null : await db.Set<TableOrder>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == line.OrderId, ct).ConfigureAwait(false);
            if (line is null || order is not { Status: TableOrderStatus.Open } || line.Status == OrderLineStatus.Cancelled)
            {
                return RestaurantResult.Fail("rest.line", "This line can't be cancelled.");
            }

            var error = await VoidAsync(line, r.Reason.Trim(), approvalId, ct).ConfigureAwait(false);
            return error ?? RestaurantResult.Ok(order.Id);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>What a sent line took from stock (the dish's ingredients), for the kitchen's substitute dialog.</summary>
    public async Task<IReadOnlyList<IssuedStockDto>> LineIngredientsAsync(Guid lineId, CancellationToken ct = default)
    {
        var line = await db.Set<TableOrderLine>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == lineId, ct).ConfigureAwait(false);
        return line is null ? [] : await stock.IssuedAsync(PosSaleService.PerLineStock, line.StockLineId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Kitchen ingredient substitute (erp-saas production screen): an ingredient is missing, so another is used.
    /// The first goes back to stock, the substitute is taken; the line's cost follows; a note tells the waiter.
    /// </summary>
    public async Task<RestaurantResult> SubstituteAsync(Guid lineId, SubstituteRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        return await RunAsync(async () =>
        {
            var line = await db.Set<TableOrderLine>().FirstOrDefaultAsync(l => l.Id == lineId, ct).ConfigureAwait(false);
            var order = line is null ? null : await db.Set<TableOrder>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == line.OrderId, ct).ConfigureAwait(false);
            if (line is null || order is not { Status: TableOrderStatus.Open } || line.Status is not (OrderLineStatus.Pending or OrderLineStatus.InPreparation))
            {
                return RestaurantResult.Fail("rest.line", "Only a dish still to be made can change an ingredient.");
            }

            if (line.StockLineId != line.Id || line.StockShare != 1)
            {
                return RestaurantResult.Fail("rest.line", "This line was split from another check; change the ingredient on the original line.");
            }

            var swapped = await stock.SubstituteAsync(new SubstituteStockRequest(PosSaleService.PerLineStock, line.Id, line.Id, Today, r.FromProductId, r.ToProductId, r.Qty),
                ct).ConfigureAwait(false);
            if (!swapped.Success)
            {
                return RestaurantResult.Fail(swapped.ErrorCode ?? "stock.failed", swapped.ErrorMessage ?? "Stock could not be updated.");
            }

            line.CostAmount += swapped.CostByLine.GetValueOrDefault(line.Id);
            var substitute = await stock.PricingAsync(r.ToProductId, null, null, line.WarehouseId, ct).ConfigureAwait(false);
            var to = substitute?.Name ?? "?";
            var note = $"→ {to}";
            line.Note = string.IsNullOrEmpty(line.Note) ? note : $"{line.Note}; {note}";
            if (line.Note.Length > 250)
            {
                line.Note = line.Note[..250];
            }

            return RestaurantResult.Ok(order.Id);
        }, ct).ConfigureAwait(false);
    }

    private async Task<RestaurantResult?> VoidAsync(TableOrderLine line, string reason, Guid? approvalId, CancellationToken ct)
    {
        if (line.Status == OrderLineStatus.Pending)
        {
            var back = await stock.ReturnAsync(PosSaleService.PerLineStock, line.StockLineId, VoidSource, line.Id, Today,
                [new ReturnStockLine(line.StockLineId, line.Id, line.StockShare)], ct).ConfigureAwait(false);
            if (!back.Success)
            {
                return RestaurantResult.Fail(back.ErrorCode ?? "stock.failed", back.ErrorMessage ?? "Stock could not be returned.");
            }

            line.StockReturned = true;
        }

        (line.Status, line.VoidedAtUtc, line.VoidedBy, line.VoidReason, line.VoidApprovalId) =
            (OrderLineStatus.Cancelled, clock.UtcNow.UtcDateTime, actor.UserId, reason.Length > 500 ? reason[..500] : reason, approvalId);
        return null;
    }

    public async Task<RestaurantResult> CancelAsync(Guid orderId, CancelOrderRequest r, Guid? approvalId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Reason))
        {
            return RestaurantResult.Fail("rest.void_reason", "Enter why the order is cancelled.");
        }

        return await RunAsync(async () =>
        {
            var order = await db.Set<TableOrder>().FirstOrDefaultAsync(o => o.Id == orderId && o.Status == TableOrderStatus.Open, ct).ConfigureAwait(false);
            if (order is null)
            {
                return RestaurantResult.Fail("rest.order", "The order is not open.");
            }

            foreach (var line in await db.Set<TableOrderLine>().Where(l => l.OrderId == orderId && l.Status != OrderLineStatus.Cancelled).ToListAsync(ct).ConfigureAwait(false))
            {
                if (await VoidAsync(line, r.Reason.Trim(), approvalId, ct).ConfigureAwait(false) is { } error)
                {
                    return error;
                }
            }

            (order.Status, order.ClosedAtUtc, order.CancelReason) = (TableOrderStatus.Cancelled, clock.UtcNow.UtcDateTime, r.Reason.Trim());
            return RestaurantResult.Ok(order.Id);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// erp-saas "Close table" (manager / emergency): frees a table whose check has nothing left to bill
    /// (no lines, or every line voided). A check with items still to pay is refused: pay or cancel it.
    /// </summary>
    public async Task<RestaurantResult> CloseTableAsync(Guid orderId, CancellationToken ct = default) =>
        await RunAsync(async () =>
        {
            var order = await db.Set<TableOrder>().FirstOrDefaultAsync(o => o.Id == orderId && o.Status == TableOrderStatus.Open, ct).ConfigureAwait(false);
            if (order is null)
            {
                return RestaurantResult.Fail("rest.order", "The order is not open.");
            }

            if (await db.Set<TableOrderLine>().AnyAsync(l => l.OrderId == orderId && l.Status != OrderLineStatus.Cancelled, ct).ConfigureAwait(false))
            {
                return RestaurantResult.Fail("rest.table_unpaid", "This table still has an unpaid order. Pay or cancel the order before closing the table.");
            }

            (order.Status, order.ClosedAtUtc, order.CancelReason) = (TableOrderStatus.Cancelled, clock.UtcNow.UtcDateTime, "Table closed");
            return RestaurantResult.Ok(order.Id);
        }, ct).ConfigureAwait(false);

    // ---- table actions --------------------------------------------------------------------------

    public async Task<RestaurantResult> UpdateAsync(Guid orderId, UpdateOrderRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var order = await db.Set<TableOrder>().FirstOrDefaultAsync(o => o.Id == orderId && o.Status == TableOrderStatus.Open, ct).ConfigureAwait(false);
        if (order is null)
        {
            return RestaurantResult.Fail("rest.order", "The order is not open.");
        }

        (order.Guests, order.WaiterId, order.CustomerName, order.CustomerPhone, order.Note) = (Math.Max(r.Guests, 0), r.WaiterId ?? order.WaiterId,
            string.IsNullOrWhiteSpace(r.CustomerName) ? null : r.CustomerName.Trim(), string.IsNullOrWhiteSpace(r.CustomerPhone) ? null : r.CustomerPhone.Trim(),
            string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim());
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return RestaurantResult.Ok(order.Id);
    }

    /// <summary>Move the check to another table of the branch (other checks may already be there).</summary>
    public async Task<RestaurantResult> MoveAsync(Guid orderId, MoveOrderRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var order = await db.Set<TableOrder>().FirstOrDefaultAsync(o => o.Id == orderId && o.Status == TableOrderStatus.Open, ct).ConfigureAwait(false);
        var table = await db.Set<DiningTable>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == r.TableId && t.IsActive && !t.IsDeleted, ct).ConfigureAwait(false);
        if (order is null || table is null || table.BranchId != order.BranchId)
        {
            return RestaurantResult.Fail("rest.move", "Choose an active table of this branch for an open order.");
        }

        order.TableId = table.Id;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return RestaurantResult.Ok(order.Id);
    }

    /// <summary>Join tables: the open checks of the other table (or one check) come into this one; their guests add up.</summary>
    public async Task<RestaurantResult> MergeAsync(Guid orderId, MergeOrderRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        return await RunAsync(async () =>
        {
            var target = await db.Set<TableOrder>().FirstOrDefaultAsync(o => o.Id == orderId && o.Status == TableOrderStatus.Open, ct).ConfigureAwait(false);
            if (target is null)
            {
                return RestaurantResult.Fail("rest.order", "The order is not open.");
            }

            var sources = await db.Set<TableOrder>().Where(o => o.Status == TableOrderStatus.Open && o.Id != orderId && o.BranchId == target.BranchId
                && ((r.FromOrderId != null && o.Id == r.FromOrderId) || (r.FromTableId != null && o.TableId == r.FromTableId))).ToListAsync(ct).ConfigureAwait(false);
            if (sources.Count == 0)
            {
                return RestaurantResult.Fail("rest.merge", "There is no open order to join.");
            }

            var ids = sources.Select(s => s.Id).ToList();
            foreach (var line in await db.Set<TableOrderLine>().Where(l => ids.Contains(l.OrderId)).ToListAsync(ct).ConfigureAwait(false))
            {
                line.OrderId = target.Id;
            }

            foreach (var s in sources)
            {
                target.Guests += s.Guests;
                target.Rounds = Math.Max(target.Rounds, s.Rounds);
                (s.Status, s.ClosedAtUtc, s.Note) = (TableOrderStatus.Merged, clock.UtcNow.UtcDateTime, $"→ {target.Number}");
            }

            return RestaurantResult.Ok(target.Id);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Split: chosen lines (or part of a line) go to another check — a new one on the same table, a check on
    /// another table, or an existing check. A part of a line keeps a share of the stock that left with it.
    /// </summary>
    public async Task<RestaurantResult> SplitAsync(Guid orderId, SplitOrderRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Lines.Count == 0 || r.Lines.Any(l => l.Qty <= 0))
        {
            return RestaurantResult.Fail("rest.split", "Choose what goes to the other check.");
        }

        return await RunAsync(async () =>
        {
            var source = await db.Set<TableOrder>().FirstOrDefaultAsync(o => o.Id == orderId && o.Status == TableOrderStatus.Open, ct).ConfigureAwait(false);
            if (source is null)
            {
                return RestaurantResult.Fail("rest.order", "The order is not open.");
            }

            var ids = r.Lines.Select(l => l.LineId).ToList();
            var lines = await db.Set<TableOrderLine>().Where(l => ids.Contains(l.Id) && l.OrderId == orderId && l.Status != OrderLineStatus.Cancelled)
                .ToDictionaryAsync(l => l.Id, ct).ConfigureAwait(false);
            if (lines.Count != r.Lines.Count || r.Lines.Any(l => l.Qty > lines[l.LineId].Qty))
            {
                return RestaurantResult.Fail("rest.split", "You can't move more than is on the line.");
            }

            var target = await TargetCheckAsync(source, r, ct).ConfigureAwait(false);
            if (target is null)
            {
                return RestaurantResult.Fail("rest.split_target", "Choose an open check or an active table of this branch.");
            }

            foreach (var s in r.Lines)
            {
                var line = lines[s.LineId];
                if (s.Qty == line.Qty)
                {
                    line.OrderId = target.Id;
                    continue;
                }

                var part = s.Qty / line.Qty;
                var copy = new TableOrderLine(target.Id, line.Round, line.ProductId, line.VariantId, line.Description, s.Qty, line.WarehouseId, line.SentAtUtc, line.SentBy)
                {
                    UnitPrice = line.UnitPrice,
                    PriceIncludesTax = line.PriceIncludesTax,
                    TaxRate = line.TaxRate,
                    OptionsJson = line.OptionsJson,
                    Note = line.Note,
                    Zone = line.Zone,
                    PrepMinutes = line.PrepMinutes,
                    Status = line.Status,
                    StartedAtUtc = line.StartedAtUtc,
                    ReadyAtUtc = line.ReadyAtUtc,
                    ServedAtUtc = line.ServedAtUtc,
                    StockLineId = line.StockLineId,
                    StockShare = line.StockShare * part,
                    CostAmount = Math.Round(line.CostAmount * part, 4),
                    NegativeApprovalId = line.NegativeApprovalId,
                };
                db.Add(copy);
                (line.Qty, line.StockShare, line.CostAmount) = (line.Qty - s.Qty, line.StockShare - copy.StockShare, line.CostAmount - copy.CostAmount);
            }

            return RestaurantResult.Ok(target.Id);
        }, ct).ConfigureAwait(false);
    }

    private async Task<TableOrder?> TargetCheckAsync(TableOrder source, SplitOrderRequest r, CancellationToken ct)
    {
        if (r.ToOrderId is { } toOrder)
        {
            return await db.Set<TableOrder>().FirstOrDefaultAsync(o => o.Id == toOrder && o.Id != source.Id && o.Status == TableOrderStatus.Open && o.BranchId == source.BranchId, ct)
                .ConfigureAwait(false);
        }

        var tableId = r.ToTableId ?? source.TableId;
        if (r.ToTableId is { } t)
        {
            var table = await db.Set<DiningTable>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == t && x.IsActive && !x.IsDeleted && x.BranchId == source.BranchId, ct)
                .ConfigureAwait(false);
            if (table is null)
            {
                return null;
            }

            var there = await db.Set<TableOrder>().Where(o => o.TableId == t && o.Status == TableOrderStatus.Open && o.Id != source.Id).ToListAsync(ct).ConfigureAwait(false);
            if (there.Count == 1)
            {
                return there[0];
            }
        }

        var till = await db.Set<Till>().AsNoTracking().FirstAsync(x => x.Id == source.TillId, ct).ConfigureAwait(false);
        var order = await NewOrderAsync(till, null, source.Type, tableId, 0, null, null, source.WaiterId, ct).ConfigureAwait(false);
        (order.ShiftId, order.Rounds) = (source.ShiftId, source.Rounds);
        return order;
    }

    // ---- payment --------------------------------------------------------------------------------

    /// <summary>The order's own waiter (or nobody yet) may always work on it; anyone else needs <see cref="RestaurantPermissions.TableOthers"/> or an approval.</summary>
    private async Task<bool> MayWorkOnAsync(TableOrder order, IReadOnlyList<ApprovalRef>? approvals, AuthorizeAction authorize, CancellationToken ct) =>
        order.WaiterId is null || order.WaiterId == actor.UserId
        || await authorize(RestaurantPermissions.TableOthers, approvals?.FirstOrDefault(a => a.Action == RestaurantPermissions.TableOthers)?.ApprovalId, ct)
            .ConfigureAwait(false);

    /// <summary>Floor designer: positions, sizes and shapes of tables (only tables that exist).</summary>
    public async Task<SalesResult> SaveLayoutAsync(SaveTableLayoutRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var ids = r.Tables.Select(t => t.TableId).ToList();
        var tables = await db.Set<DiningTable>().Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct).ConfigureAwait(false);
        foreach (var item in r.Tables)
        {
            if (tables.TryGetValue(item.TableId, out var t))
            {
                (t.PosX, t.PosY, t.Width, t.Height, t.Shape) =
                    (Math.Max(0, item.PosX), Math.Max(0, item.PosY), Math.Clamp(item.Width, 1, 8), Math.Clamp(item.Height, 1, 8), item.Shape == 1 ? 1 : 0);
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new SalesResult(true, null, null);
    }

    /// <summary>Pays a check: a POS sale (#PDV / #CRD / #INT) of its lines, without taking the stock again; the table frees when its last check is paid.</summary>
    public async Task<PosSaleResult> PayAsync(Guid orderId, PayOrderRequest r, AuthorizeAction authorize, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var order = await db.Set<TableOrder>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct).ConfigureAwait(false);
        if (order is { Status: TableOrderStatus.Paid, SaleId: { } paid })
        {
            var done = await db.Set<PosSale>().AsNoTracking().FirstAsync(s => s.Id == paid, ct).ConfigureAwait(false);
            return new PosSaleResult(true, null, null, done.Id, done.Number, done.Total, done.Change); // paid twice (retry)
        }

        if (order is not { Status: TableOrderStatus.Open })
        {
            return PosSaleResult.Fail("rest.order", "The order is not open.");
        }

        if (!await MayWorkOnAsync(order, r.Approvals, authorize, ct).ConfigureAwait(false))
        {
            return PosSaleResult.NeedsApproval(RestaurantPermissions.TableOthers, "This table belongs to another waiter.");
        }

        var lines = await db.Set<TableOrderLine>().AsNoTracking().Where(l => l.OrderId == orderId && l.Status != OrderLineStatus.Cancelled)
            .OrderBy(l => l.Round).ThenBy(l => l.SentAtUtc).ToListAsync(ct).ConfigureAwait(false);
        if (lines.Count == 0)
        {
            return PosSaleResult.Fail("rest.empty", "Nothing to pay on this check.");
        }

        var request = new CreatePosSaleRequest(r.ClientOrderId, r.DocumentType, r.CustomerId, order.WarehouseId,
            lines.Select(l => new PosLineRequest(l.ProductId, l.VariantId, l.Qty, OptionsOf(l), null, null, 0, l.WarehouseId)).ToList(),
            r.CartDiscount, r.Tip, r.Payments, order.TableId is null ? order.CustomerName : null, r.Approvals);
        var result = await sales.CreateAsync(request, authorize, new PrepaidStock(PosSaleService.PerLineStock, Guid.Empty, lines.Select(l => l.Id).ToList(),
            lines.Select(l => l.CostAmount).ToList()), ct).ConfigureAwait(false);
        if (!result.Success)
        {
            return result;
        }

        var tracked = await db.Set<TableOrder>().FirstAsync(o => o.Id == orderId, ct).ConfigureAwait(false);
        (tracked.Status, tracked.SaleId, tracked.ClosedAtUtc) = (TableOrderStatus.Paid, result.Id, clock.UtcNow.UtcDateTime);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return result;
    }

    private static List<ChosenOption>? OptionsOf(TableOrderLine l)
    {
        if (l.OptionsJson is null)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(l.OptionsJson);
        return doc.RootElement.TryGetProperty("options", out var o) && o.ValueKind == JsonValueKind.Array
            ? o.Deserialize<List<ChosenOption>>(Json)
            : null;
    }

    // ---- helpers --------------------------------------------------------------------------------

    internal static decimal LineTotal(TableOrderLine l) =>
        l.Status == OrderLineStatus.Cancelled ? 0 : Math.Round(l.Qty * l.UnitPrice * (l.PriceIncludesTax ? 1 : 1 + (l.TaxRate / 100m)), 2, MidpointRounding.AwayFromZero);

    private async Task<(Till? Till, CashSessionDto? Shift, RestaurantResult? Error)> TillAndShiftAsync(CancellationToken ct)
    {
        var till = await setup.CurrentTillAsync(ct).ConfigureAwait(false);
        if (till is not { IsActive: true })
        {
            return (null, null, RestaurantResult.Fail("pos.till", "This PC isn't an active till."));
        }

        if (till.WarehouseId is null)
        {
            return (null, null, RestaurantResult.Fail("pos.warehouse", "Choose the warehouse this till sells from (POS setup)."));
        }

        var shift = await treasury.OpenSessionAsync(till.Id, ct).ConfigureAwait(false);
        if (shift is null)
        {
            return (null, null, RestaurantResult.Fail("pos.no_shift", "Open the shift on this till first."));
        }

        return await treasury.IsDayClosedAsync(till.BranchId, Today, ct).ConfigureAwait(false)
            ? (null, null, RestaurantResult.Fail("pos.day_closed", "The day is closed for this branch."))
            : (till, shift, null);
    }

    private async Task<List<OrderSummaryDto>> SummariesAsync(IQueryable<TableOrder> query, UserNames names, CancellationToken ct)
    {
        var orders = await query.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var ids = orders.Select(o => o.Id).ToList();
        var lines = await db.Set<TableOrderLine>().AsNoTracking().Where(l => ids.Contains(l.OrderId)).ToListAsync(ct).ConfigureAwait(false);
        var tableIds = orders.Where(o => o.TableId != null).Select(o => o.TableId!.Value).Distinct().ToList();
        var tables = await db.Set<DiningTable>().AsNoTracking().Where(t => tableIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct).ConfigureAwait(false);
        var who = await names(orders.Where(o => o.WaiterId != null).Select(o => o.WaiterId!.Value).Distinct().ToList(), ct).ConfigureAwait(false);
        return orders.Select(o =>
        {
            var mine = lines.Where(l => l.OrderId == o.Id && l.Status != OrderLineStatus.Cancelled).ToList();
            return new OrderSummaryDto(o.Id, o.Number, (int)o.Type, o.TableId, o.TableId is { } t ? tables.GetValueOrDefault(t) : null, o.Guests, o.WaiterId,
                o.WaiterId is { } w ? who.GetValueOrDefault(w) : null, o.CustomerName, o.OpenedAtUtc, mine.Sum(LineTotal), mine.Count,
                mine.Count(l => l.Status is OrderLineStatus.Pending or OrderLineStatus.InPreparation), mine.Count(l => l.Status == OrderLineStatus.Ready));
        }).ToList();
    }

    /// <summary>One database transaction; on failure nothing is kept.</summary>
    private async Task<RestaurantResult> RunAsync(Func<Task<RestaurantResult>> work, CancellationToken ct)
    {
        var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false) : null;
        try
        {
            var result = await work().ConfigureAwait(false);
            if (!result.Success)
            {
                db.ChangeTracker.Clear();
                if (tx is not null)
                {
                    await tx.RollbackAsync(ct).ConfigureAwait(false);
                }

                return result;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            if (tx is not null)
            {
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }

            return result;
        }
        finally
        {
            if (tx is not null)
            {
                await tx.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
