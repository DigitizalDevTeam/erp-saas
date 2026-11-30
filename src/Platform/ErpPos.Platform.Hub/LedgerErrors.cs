using ErpPos.Accounting.Infrastructure;

namespace ErpPos.Platform.Hub;

/// <summary>
/// The ledger refused a posting (closed period, unbalanced journal, missing account mapping): the
/// whole save was rolled back. Answered as an ordinary failed result (every result type carries
/// success / errorCode / errorMessage), so the PC shows the reason instead of a crash.
/// </summary>
internal sealed class LedgerErrors(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PeriodLockedException or JournalRejectedException or MappingMissingException && !context.Response.HasStarted)
        {
            var code = ex switch
            {
                PeriodLockedException => "ledger.period_locked",
                MappingMissingException => "ledger.mapping_missing",
                _ => "ledger.rejected",
            };
            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status200OK;
            await context.Response.WriteAsJsonAsync(new { success = false, errorCode = code, errorMessage = ex.Message }).ConfigureAwait(false);
        }
    }
}
