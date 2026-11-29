using ErpPos.Accounting.Infrastructure;

namespace ErpPos.Platform.Hub;

/// <summary>Posts due recurring journals once an hour (catching up after the server was off).</summary>
internal sealed partial class RecurringScheduler(IServiceScopeFactory scopes, ILogger<RecurringScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var report = await scope.ServiceProvider.GetRequiredService<RecurringService>().RunDueAsync(stoppingToken).ConfigureAwait(false);
                if (report.Created > 0 || report.Errors.Count > 0)
                {
                    Ran(logger, report.Created, report.Errors.Count);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Failed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Recurring journals: {Created} posted, {Errors} refused.")]
    private static partial void Ran(ILogger logger, int created, int errors);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recurring journal run failed.")]
    private static partial void Failed(ILogger logger, Exception ex);
}
