using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.Settings.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Settings.Infrastructure;

/// <summary>
/// Hands out document numbers under a row lock (MariaDB <c>SELECT … FOR UPDATE</c>), so concurrent
/// tills never get the same number (AUDIT D8). Must run inside the caller's transaction, so a
/// failed document does not leave a gap: the lock and the increment roll back with it.
/// </summary>
public sealed class DocumentNumbering(ErpPosDbContext db) : IDocumentNumbering
{
    public Task<string> NextAsync(string documentType, DateOnly businessDate, Guid? tillId = null, CancellationToken cancellationToken = default) =>
        TakeAsync(documentType, businessDate, tillId, null, cancellationToken);

    public Task<string> NextForTillAsync(string documentType, DateOnly businessDate, Guid tillId, string tillCode, CancellationToken cancellationToken = default) =>
        TakeAsync(documentType, businessDate, tillId, tillCode, cancellationToken);

    private async Task<string> TakeAsync(string documentType, DateOnly businessDate, Guid? tillId, string? tillCode, CancellationToken cancellationToken)
    {
        var year = businessDate.Year;
        var series = await LockAsync(documentType, year, tillId, cancellationToken).ConfigureAwait(false);
        if (series is null)
        {
            series = await CreateFromTemplateAsync(documentType, year, tillId, tillCode, cancellationToken).ConfigureAwait(false);
        }

        var number = series.Take();
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return number;
    }

    private async Task<DocumentSeries?> LockAsync(string type, int year, Guid? tillId, CancellationToken ct)
    {
        if (!db.Database.IsRelational())
        {
            // Unit tests (in-memory provider): no row locks.
            return await db.Set<DocumentSeries>()
                .FirstOrDefaultAsync(s => s.DocumentType == type && s.FiscalYear == year && s.TillId == tillId, ct).ConfigureAwait(false);
        }

        // <=> is MariaDB's null-safe equality, so "no till" matches back-office series.
        return await db.Set<DocumentSeries>()
            .FromSqlInterpolated($"SELECT * FROM set_document_series WHERE document_type = {type} AND fiscal_year = {year} AND till_id <=> {tillId} FOR UPDATE")
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    /// <summary>First document of the year (or of a new till): new series from the template, starting at 1.</summary>
    private async Task<DocumentSeries> CreateFromTemplateAsync(string type, int year, Guid? tillId, string? tillCode, CancellationToken ct)
    {
        var template = await db.Set<DocumentSeries>().AsNoTracking()
            .FirstOrDefaultAsync(s => s.DocumentType == type && s.FiscalYear == null && s.TillId == null, ct).ConfigureAwait(false);
        var defaults = DocumentTypes.Defaults.FirstOrDefault(d => d.Type == type);
        var prefix = template?.Prefix ?? defaults.Prefix ?? type.ToUpperInvariant();
        if (!string.IsNullOrWhiteSpace(tillCode))
        {
            prefix += tillCode.Trim() + "-"; // "#PDV" + till 2 → "#PDV2-00001"
        }

        var series = new DocumentSeries(type, prefix, template?.Padding ?? 5, year, tillId);
        db.Add(series);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // Another till created it at the same moment (unique index): use theirs, locked.
            db.Entry(series).State = EntityState.Detached;
            return await LockAsync(type, year, tillId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Could not create number series {type}/{year}.");
        }

        return series;
    }
}
