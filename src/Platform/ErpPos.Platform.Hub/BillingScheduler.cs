using ErpPos.Sales.Infrastructure;

namespace ErpPos.Platform.Hub;

/// <summary>Recurring billing runs only in the Hub (PHASE-06): every hour it makes the contract invoices that are due.</summary>
internal sealed partial class BillingScheduler(IServiceScopeFactory scopes, ILogger<BillingScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var report = await scope.ServiceProvider.GetRequiredService<BillingService>().RunDueAsync(null, stoppingToken).ConfigureAwait(false);
                if (report.Invoices > 0 || report.Errors.Count > 0)
                {
                    Ran(logger, report.Invoices, report.Errors.Count);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Failed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Billing contracts: {Invoices} invoices made, {Errors} refused.")]
    private static partial void Ran(ILogger logger, int invoices, int errors);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Billing contract run failed.")]
    private static partial void Failed(ILogger logger, Exception ex);
}
