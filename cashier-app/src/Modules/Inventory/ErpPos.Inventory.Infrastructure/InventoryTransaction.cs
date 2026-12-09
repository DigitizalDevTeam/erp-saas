using ErpPos.Inventory.Contracts;
using ErpPos.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>
/// Runs stock work in one database transaction: numbers, documents, movements and balances all or
/// nothing. When two PCs post the same product at once, the later one retries (up to 3 times).
/// </summary>
internal static class InventoryTransaction
{
    public static async Task<InventoryResult> RunAsync(ErpPosDbContext db, Func<Task<InventoryResult>> work, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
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
            catch (DbUpdateException) when (attempt < 3)
            {
                db.ChangeTracker.Clear();
                if (tx is not null)
                {
                    await tx.RollbackAsync(ct).ConfigureAwait(false);
                }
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
}
