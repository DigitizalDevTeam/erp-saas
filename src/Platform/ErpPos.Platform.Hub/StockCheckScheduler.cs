using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Data.Platform;

namespace ErpPos.Platform.Hub;

/// <summary>
/// Nightly consistency check (PRODUCTS-INVENTORY §3.5): every stock balance must equal the sum of
/// its ledger movements. It never should differ; if it does, admins are told at once instead of
/// running repair commands later (as erp-saas had to).
/// </summary>
internal sealed partial class StockCheckScheduler(IServiceScopeFactory scopes, ILogger<StockCheckScheduler> logger) : BackgroundService
{
    private static readonly TimeOnly RunAt = new(3, 30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateOnly? lastRun = null;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            var now = DateTime.Now;
            var today = DateOnly.FromDateTime(now);
            if (lastRun == today || TimeOnly.FromDateTime(now) < RunAt)
            {
                continue;
            }

            lastRun = today;
            try
            {
                using var scope = scopes.CreateScope();
                var differences = await scope.ServiceProvider.GetRequiredService<StockService>().FindDifferencesAsync(stoppingToken).ConfigureAwait(false);
                if (differences.Count == 0)
                {
                    continue;
                }

                LogDifferences(logger, differences.Count, string.Join("; ", differences.Take(20)));
                await scope.ServiceProvider.GetRequiredService<INotifier>().NotifyPermissionAsync("inventory.setup.manage",
                    new NotificationMessage("stock.mismatch", "Notify_stock_mismatch", differences.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogError(logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Stock check: {Count} balance(s) differ from the ledger: {Details}")]
    private static partial void LogDifferences(ILogger logger, int count, string details);

    [LoggerMessage(Level = LogLevel.Error, Message = "Stock check failed")]
    private static partial void LogError(ILogger logger, Exception ex);
}
