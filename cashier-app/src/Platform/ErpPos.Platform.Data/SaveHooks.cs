using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ErpPos.Platform.Data;

/// <summary>
/// Runs just before a save, inside it: what a hook adds to the context is saved in the same
/// transaction as the change that caused it. Used by Accounting to post journals from documents,
/// stock and money movements (ACCOUNTING §3.1 rule 5: document, stock and journal saved together).
/// </summary>
public interface ISaveHook
{
    /// <summary>Lower runs first.</summary>
    int Order => 0;

    Task BeforeSaveAsync(DbContext context, CancellationToken cancellationToken);
}

/// <summary>Calls every registered <see cref="ISaveHook"/> before each save.</summary>
public sealed class SaveHookInterceptor(IEnumerable<ISaveHook> hooks) : SaveChangesInterceptor
{
    private readonly IReadOnlyList<ISaveHook> _hooks = hooks.OrderBy(h => h.Order).ToList();

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is { } context)
        {
            foreach (var hook in _hooks)
            {
                hook.BeforeSaveAsync(context, CancellationToken.None).GetAwaiter().GetResult();
            }
        }

        return base.SavingChanges(eventData, result);
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context)
        {
            foreach (var hook in _hooks)
            {
                await hook.BeforeSaveAsync(context, cancellationToken).ConfigureAwait(false);
            }
        }

        return await base.SavingChangesAsync(eventData, result, cancellationToken).ConfigureAwait(false);
    }
}
