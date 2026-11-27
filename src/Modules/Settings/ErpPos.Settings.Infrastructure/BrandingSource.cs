using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using ErpPos.Settings.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Settings.Infrastructure;

/// <summary>Company branding for documents, from Settings → Company (logo from the server file store). The language is the one
/// selected on the PC asking (see <see cref="DocumentLanguage"/>), else the company document language.</summary>
internal sealed class BrandingSource(ErpPosDbContext db, FileStore files, DocumentLanguage? language = null) : IDocumentBrandingSource
{
    public async Task<DocumentBranding> GetAsync(CancellationToken cancellationToken = default)
    {
        var c = await db.Set<Company>().AsNoTracking().FirstAsync(cancellationToken).ConfigureAwait(false);
        var logo = c.LogoFile is not null && files.Exists(c.LogoFile)
            ? await files.ReadAsync(c.LogoFile, cancellationToken).ConfigureAwait(false)
            : null;
        return new DocumentBranding(c.Name, c.TaxNumber, c.Address, c.Phone, c.Email, c.Website,
            string.IsNullOrWhiteSpace(c.AccentColor) ? "#1F4E79" : c.AccentColor, c.DocumentFooter, logo, language?.Requested ?? c.DocumentLanguage, c.BaseCurrency);
    }
}
