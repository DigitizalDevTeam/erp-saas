using System.Security.Claims;
using ErpPos.Identity.Api;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ErpPos.Inventory.Api;

/// <summary>Stock rules, the low-stock list, zone source warehouses, and the low-stock alert after each request.</summary>
public static partial class RuleEndpoints
{
    public static IEndpointRouteBuilder MapStockRuleEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/inventory/products/{id:guid}/stock-rules", async (Guid id, StockRuleService s, CancellationToken ct) =>
            Results.Ok(await s.GetAsync(id, ct).ConfigureAwait(false))).RequirePermission(InventoryPermissions.ProductsView);
        app.MapPut("/api/v1/inventory/products/{id:guid}/stock-rules", async (Guid id, SaveStockRulesRequest r, StockRuleService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(id, r, ct).ConfigureAwait(false))).RequirePermission(InventoryPermissions.ProductsManage);

        app.MapGet(StockRuleApi.LowStock, async (Guid? warehouseId, HttpContext http, InventorySetupService setup, StockRuleService s, CancellationToken ct) =>
            Results.Ok(await s.LowStockAsync(await StockEndpoints.AllowedAsync(http, setup, warehouseId, needReceive: false, ct).ConfigureAwait(false), ct).ConfigureAwait(false)))
            .RequirePermission(StockPermissions.View);

        app.MapGet(StockRuleApi.ZoneSources, async (StockRuleService s, CancellationToken ct) =>
            Results.Ok(await s.ZoneSourcesAsync(ct).ConfigureAwait(false))).RequirePermission(InventoryPermissions.Setup);
        app.MapPut(StockRuleApi.ZoneSources, async (ZoneSourcesDto r, StockRuleService s, CancellationToken ct) =>
            Results.Ok(await s.SaveZoneSourcesAsync(r, ct).ConfigureAwait(false))).RequirePermission(InventoryPermissions.Setup);
        return app;
    }

    /// <summary>
    /// After each request that moved stock (and committed or rolled back), checks the products it
    /// touched against their minimum and notifies. Runs after the response work, so it never
    /// changes the result of the request itself.
    /// </summary>
    public static IApplicationBuilder UseLowStockAlerts(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        await next(context).ConfigureAwait(false);
        var monitor = context.RequestServices.GetService<LowStockMonitor>();
        if (monitor is not { HasWork: true })
        {
            return;
        }

        try
        {
            await monitor.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LowStockCheckFailed(context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("LowStock"), ex);
        }
    });

    [LoggerMessage(Level = LogLevel.Warning, Message = "Low-stock check failed")]
    private static partial void LowStockCheckFailed(ILogger logger, Exception exception);

    /// <summary>The user's default warehouse in a branch (for ordering POS candidates).</summary>
    internal static async Task<Guid?> UserDefaultAsync(HttpContext http, InventorySetupService setup, Guid branchId, CancellationToken ct)
    {
        if (PermissionEndpoints.CurrentUserId(http) is not { } user)
        {
            return null;
        }

        var mine = await setup.WarehousesForUserAsync(user, http.User.HasClaim(ClaimTypes.Role, "admin"), ct).ConfigureAwait(false);
        return mine.FirstOrDefault(w => w.IsDefault && w.BranchId == branchId)?.WarehouseId;
    }
}
