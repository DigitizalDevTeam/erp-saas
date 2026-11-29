using ErpPos.Identity.Api;
using ErpPos.Identity.Application;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Sales.Api;

/// <summary>Sales module: setup, customers and POS documents.</summary>
public static class SalesEndpoints
{
    public static IEndpointRouteBuilder MapSalesEndpoints(this IEndpointRouteBuilder app)
    {
        // ---- setup ----
        app.MapGet(SalesApi.PaymentMethods, async (bool? includeInactive, SalesSetupService s, CancellationToken ct) =>
            Results.Ok(await s.PaymentMethodsAsync(includeInactive ?? false, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Sell);
        app.MapPost(SalesApi.PaymentMethods, async (SavePaymentMethodRequest r, SalesSetupService s, CancellationToken ct) =>
            Results.Ok(await s.SavePaymentMethodAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Setup);
        app.MapPut(SalesApi.PaymentMethods + "/{id:guid}", async (Guid id, SavePaymentMethodRequest r, SalesSetupService s, CancellationToken ct) =>
            Results.Ok(await s.SavePaymentMethodAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Setup);

        app.MapGet(SalesApi.PriceLevels, async (SalesSetupService s, CancellationToken ct) =>
            Results.Ok(await s.PriceLevelsAsync(ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.CustomersView);
        app.MapPost(SalesApi.PriceLevels, async (SavePriceLevelRequest r, SalesSetupService s, CancellationToken ct) =>
            Results.Ok(await s.SavePriceLevelAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Setup);
        app.MapPut(SalesApi.PriceLevels + "/{id:guid}", async (Guid id, SavePriceLevelRequest r, SalesSetupService s, CancellationToken ct) =>
            Results.Ok(await s.SavePriceLevelAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Setup);

        app.MapGet("/api/v1/sales/products/{id:guid}/branch-prices", async (Guid id, SalesSetupService s, CancellationToken ct) =>
            Results.Ok(await s.BranchPricesAsync(id, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Sell);
        app.MapPut("/api/v1/sales/products/{id:guid}/branch-prices", async (Guid id, SaveBranchPricesRequest r, SalesSetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveBranchPricesAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Setup);

        app.MapGet(SalesApi.Tills, async (SalesSetupService s, CancellationToken ct) =>
            Results.Ok(await s.TillsAsync(ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Setup);
        app.MapPut(SalesApi.Tills + "/{id:guid}", async (Guid id, SaveTillRequest r, SalesSetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveTillAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Setup);
        app.MapGet(SalesApi.MyTill, async (SalesSetupService s, CancellationToken ct) =>
            await s.CurrentTillAsync(ct).ConfigureAwait(false) is { } t
                ? Results.Ok(new TillDto(t.Id, t.PairedDeviceId, t.BranchId, t.Code, t.Name, t.WarehouseId, t.IsActive))
                : Results.NotFound()).RequirePermission(SalesPermissions.Sell);

        app.MapGet(SalesApi.Settings, async (SalesSetupService s, CancellationToken ct) =>
        {
            await s.EnsureDefaultsAsync(ct).ConfigureAwait(false);
            var p = await s.SettingsAsync(ct).ConfigureAwait(false);
            return Results.Ok(new PosSettingsDto(p.MaxDiscountPercent, p.WalkInCustomerId));
        }).RequirePermission(SalesPermissions.Sell);
        app.MapPut(SalesApi.Settings, async (PosSettingsDto r, SalesSetupService s, CancellationToken ct) =>
            Results.Ok(await s.SaveSettingsAsync(r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Setup);

        // ---- customers ----
        app.MapGet(SalesApi.Customers, async (string? q, bool? includeInactive, CustomerService s, CancellationToken ct) =>
            Results.Ok(await s.ListAsync(q, includeInactive ?? false, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.CustomersView);
        app.MapGet(SalesApi.Customers + "/{id:guid}", async (Guid id, CustomerService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } c ? Results.Ok(c) : Results.NotFound()).RequirePermission(SalesPermissions.CustomersView);
        app.MapPost(SalesApi.Customers, async (SaveCustomerRequest r, CustomerService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(null, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.CustomersManage);
        app.MapPut(SalesApi.Customers + "/{id:guid}", async (Guid id, SaveCustomerRequest r, CustomerService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.CustomersManage);
        app.MapGet("/api/v1/sales/customers/{id:guid}/balance", async (Guid id, CustomerService s, CancellationToken ct) =>
            await s.BalanceAsync(id, ct).ConfigureAwait(false) is { } b ? Results.Ok(b) : Results.NotFound()).RequirePermission(SalesPermissions.CustomersView);

        // ---- POS documents ----
        app.MapGet(SalesApi.Catalog, async (PosCatalogService s, CancellationToken ct) =>
            Results.Ok(await s.CatalogAsync(ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Sell);
        app.MapPost(SalesApi.Quote, async (QuoteRequest r, PosSaleService s, CancellationToken ct) =>
            Results.Ok(await s.QuoteAsync(r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Sell);

        app.MapPost(SalesApi.Sales, async (CreatePosSaleRequest r, HttpContext http, PosSaleService s, InvoiceService invoices, CancellationToken ct) =>
        {
            var result = await s.CreateAsync(r, Authorizer(http), ct).ConfigureAwait(false);

            // A credit sale is invoiced (FT) as it's made; the invoice has its own save after the sale's.
            if (result is { Success: true, Id: { } saleId } && r.DocumentType == (int)ErpPos.Sales.Domain.PosDocumentType.CreditSale)
            {
                await invoices.IssueAsync(saleId, new IssueInvoiceRequest(null), ct).ConfigureAwait(false);
            }

            return Results.Ok(result);
        }).RequirePermission(SalesPermissions.Sell);

        // Invoices (FT / FR) and the POS audit.
        app.MapPost("/api/v1/pos/sales/{id:guid}/invoice", async (Guid id, IssueInvoiceRequest r, InvoiceService s, CancellationToken ct) =>
            Results.Ok(await s.IssueAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Sell);
        app.MapGet(InvoiceApi.Invoices, async (DateOnly? from, DateOnly? to, Guid? customerId, string? q, InvoiceService s, CancellationToken ct) =>
        {
            var end = to ?? DateOnly.FromDateTime(DateTime.UtcNow);
            return Results.Ok(await s.ListAsync(from ?? end.AddDays(-30), end, customerId, q, ct).ConfigureAwait(false));
        }).RequireAnyPermission(SalesPermissions.CustomersView, SalesPermissions.Sell);
        app.MapGet("/api/v1/sales/invoices/{id:guid}", async (Guid id, InvoiceService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } i ? Results.Ok(i) : Results.NotFound())
            .RequireAnyPermission(SalesPermissions.CustomersView, SalesPermissions.Sell);
        app.MapGet("/api/v1/sales/invoices/{id:guid}/print", async (Guid id, bool? copy, InvoiceService s, CancellationToken ct) =>
            await s.PrintAsync(id, copy ?? false, ct).ConfigureAwait(false) is { } doc
                ? Results.Ok(new ErpPos.Settings.Contracts.RenderedDocumentDto($"invoice-{id:N}.pdf", Convert.ToBase64String(doc.Pdf),
                    doc.Pages.Select(Convert.ToBase64String).ToList(), doc.RasterDpi))
                : Results.NotFound()).RequireAnyPermission(SalesPermissions.CustomersView, SalesPermissions.Sell);
        app.MapGet(InvoiceApi.PosAudit, async (DateOnly? from, DateOnly? to, Guid? tillId, InvoiceService s, ErpPos.Platform.Data.ErpPosDbContext db,
            CancellationToken ct) =>
        {
            var end = to ?? DateOnly.FromDateTime(DateTime.UtcNow);
            ApprovalApprovers approvers = async (ids, c) => await db.Set<ErpPos.Identity.Domain.Approval>().AsNoTracking().Where(a => ids.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => a.ApprovedBy, c).ConfigureAwait(false);
            return Results.Ok(await s.AuditAsync(from ?? end.AddDays(-7), end, tillId, Names(db), approvers, ct).ConfigureAwait(false));
        }).RequireAnyPermission(SalesPermissions.DayClose, SalesPermissions.ShiftClose);
        app.MapGet(SalesApi.Sales, async (DateOnly? from, DateOnly? to, Guid? tillId, string? q, PosSaleService s, CancellationToken ct) =>
            Results.Ok(await s.ListAsync(from, to, tillId, q, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Sell);
        app.MapGet("/api/v1/pos/sales/{id:guid}", async (Guid id, PosSaleService s, CancellationToken ct) =>
            await s.GetAsync(id, ct).ConfigureAwait(false) is { } sale ? Results.Ok(sale) : Results.NotFound()).RequirePermission(SalesPermissions.Sell);

        // 80 mm receipt; copy=true is a re-print, marked "2ª VIA".
        app.MapGet("/api/v1/pos/sales/{id:guid}/receipt", async (Guid id, bool? copy, PosSaleService sales, PosPrints prints, ErpPos.Platform.Data.ErpPosDbContext db, CancellationToken ct) =>
        {
            var sale = await sales.GetAsync(id, ct).ConfigureAwait(false);
            if (sale is null)
            {
                return Results.NotFound();
            }

            var userId = await db.Set<ErpPos.Sales.Domain.PosSale>().Where(s => s.Id == id).Select(s => s.UserId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            var cashier = userId is { } u
                ? await db.Set<ErpPos.Identity.Domain.User>().Where(x => x.Id == u).Select(x => x.DisplayName).FirstOrDefaultAsync(ct).ConfigureAwait(false)
                : null;
            var doc = await prints.ReceiptAsync(id, copy ?? false, cashier, ct).ConfigureAwait(false);
            return doc is null ? Results.NotFound() : Results.Ok(new ErpPos.Settings.Contracts.RenderedDocumentDto($"{sale.Summary.Number}.pdf",
                Convert.ToBase64String(doc.Pdf), doc.Pages.Select(Convert.ToBase64String).ToList(), doc.RasterDpi));
        }).RequirePermission(SalesPermissions.Sell);

        // Cancel and refund are sensitive actions: "with approval" users send a manager approval (X-Approval-Id).
        app.MapPost("/api/v1/pos/sales/{id:guid}/void", async (Guid id, VoidSaleRequest r, HttpContext http, PosSaleService s, CancellationToken ct) =>
            Results.Ok(await s.VoidAsync(id, r, ApprovalOf(http), ct).ConfigureAwait(false))).RequireAction(SalesPermissions.Void);
        app.MapPost(SalesApi.Returns, async (CreateReturnRequest r, PosSaleService s, CancellationToken ct) =>
            Results.Ok(await s.ReturnAsync(r, ct).ConfigureAwait(false))).RequireAction(SalesPermissions.Refund);

        // ---- shifts (= treasury cash sessions) and day close ----
        app.MapGet(SalesApi.Shift, async (ShiftService s, ErpPos.Platform.Data.ErpPosDbContext db, CancellationToken ct) =>
            await s.StateAsync(Names(db), ct).ConfigureAwait(false) is { } st ? Results.Ok(st) : Results.NotFound()).RequirePermission(SalesPermissions.Sell);
        app.MapPost(SalesApi.ShiftOpen, async (OpenShiftRequest r, ShiftService s, CancellationToken ct) =>
            Results.Ok(await s.OpenAsync(r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Sell);
        app.MapPost(SalesApi.ShiftCash, async (CashMoveRequest r, ShiftService s, CancellationToken ct) =>
            Results.Ok(await s.CashAsync(r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.CashMovement);
        app.MapGet("/api/v1/pos/shifts/{id:guid}/report", async (Guid id, ShiftService s, ErpPos.Platform.Data.ErpPosDbContext db, CancellationToken ct) =>
            await s.ReportAsync(id, Names(db), ct).ConfigureAwait(false) is { } r ? Results.Ok(r) : Results.NotFound()).RequirePermission(SalesPermissions.Sell);
        app.MapPost("/api/v1/pos/shifts/{id:guid}/close", async (Guid id, CloseShiftRequest r, ShiftService s, CancellationToken ct) =>
            Results.Ok(await s.CloseAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.ShiftClose);
        app.MapGet("/api/v1/pos/shifts/{id:guid}/print", async (Guid id, ShiftService s, ShiftPrints prints, ErpPos.Platform.Data.ErpPosDbContext db, CancellationToken ct) =>
            await s.ReportAsync(id, Names(db), ct).ConfigureAwait(false) is { } r
                ? Results.Ok(Rendered($"{r.Shift.Number}.pdf", await prints.ShiftAsync(r, ct).ConfigureAwait(false)))
                : Results.NotFound()).RequirePermission(SalesPermissions.Sell);
        app.MapGet(SalesApi.Shifts, async (Guid? branchId, DateOnly? date, ShiftService s, ErpPos.Platform.Data.ErpPosDbContext db, CancellationToken ct) =>
            Results.Ok(await s.ShiftsAsync(branchId, date, Names(db), ct).ConfigureAwait(false))).RequireAnyPermission(SalesPermissions.ShiftClose, SalesPermissions.DayClose);

        app.MapGet(SalesApi.DayClose, async (Guid? branchId, DateOnly? date, ShiftService s, ErpPos.Platform.Data.ErpPosDbContext db, CancellationToken ct) =>
            await s.DayAsync(branchId, date, Names(db), ct).ConfigureAwait(false) is { } d ? Results.Ok(d) : Results.NotFound())
            .RequireAnyPermission(SalesPermissions.ShiftClose, SalesPermissions.DayClose);
        app.MapPost(SalesApi.DayClose, async (DayCloseRequest r, ShiftService s, CancellationToken ct) =>
            Results.Ok(await s.CloseDayAsync(r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.DayClose);
        app.MapPost(SalesApi.DayReopen, async (DayCloseRequest r, ShiftService s, CancellationToken ct) =>
            Results.Ok(await s.ReopenDayAsync(r, ct).ConfigureAwait(false))).RequirePermission(SalesPermissions.Setup);
        app.MapGet(SalesApi.DayPrint, async (Guid? branchId, DateOnly? date, ShiftService s, ShiftPrints prints, ErpPos.Platform.Data.ErpPosDbContext db, CancellationToken ct) =>
            await s.DayAsync(branchId, date, Names(db), ct).ConfigureAwait(false) is { } d
                ? Results.Ok(Rendered($"EOD-{d.BusinessDate:yyyyMMdd}.pdf", await prints.DayAsync(d, ct).ConfigureAwait(false)))
                : Results.NotFound()).RequireAnyPermission(SalesPermissions.ShiftClose, SalesPermissions.DayClose);

        app.MapRestaurantEndpoints();
        return app;
    }

    internal static ErpPos.Settings.Contracts.RenderedDocumentDto Rendered(string fileName, ErpPos.Platform.Documents.RenderedDocument doc) =>
        new(fileName, Convert.ToBase64String(doc.Pdf), doc.Pages.Select(Convert.ToBase64String).ToList(), doc.RasterDpi);

    /// <summary>User display names for shift reports (Identity users).</summary>
    internal static UserNames Names(ErpPos.Platform.Data.ErpPosDbContext db) => async (ids, ct) =>
        await db.Set<ErpPos.Identity.Domain.User>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct).ConfigureAwait(false);

    internal static Guid? ApprovalOf(HttpContext http) =>
        Guid.TryParse(http.Request.Headers[PermissionEndpoints.ApprovalHeader].ToString(), out var a) ? a : null;

    /// <summary>Checks a sensitive action for the logged-in user (Yes, or With approval + a valid approval).</summary>
    internal static AuthorizeAction Authorizer(HttpContext http) => async (action, approvalId, ct) =>
        PermissionEndpoints.CurrentUserId(http) is { } user
        && await http.RequestServices.GetRequiredService<PermissionService>().AuthorizeActionAsync(user, action, approvalId, ct).ConfigureAwait(false);
}
