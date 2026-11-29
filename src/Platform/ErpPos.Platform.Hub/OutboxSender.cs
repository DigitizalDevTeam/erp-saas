using ErpPos.Settings.Infrastructure;

namespace ErpPos.Platform.Hub;

/// <summary>Sends queued emails every half minute (Hub outbox, PHASE-00).</summary>
internal sealed partial class OutboxSender(IServiceScopeFactory scopes, ILogger<OutboxSender> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var sent = await scope.ServiceProvider.GetRequiredService<EmailService>().SendDueAsync(stoppingToken).ConfigureAwait(false);
                if (sent > 0)
                {
                    Sent(logger, sent);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Failed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Outbox: {Count} email(s) sent.")]
    private static partial void Sent(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox run failed.")]
    private static partial void Failed(ILogger logger, Exception ex);
}
