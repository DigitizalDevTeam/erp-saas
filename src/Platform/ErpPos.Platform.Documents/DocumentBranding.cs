namespace ErpPos.Platform.Documents;

/// <summary>
/// The one company branding used by every printed document (PRINT-DOCUMENTS: no per-document
/// templates, colours or logos). Read from Settings → Company.
/// </summary>
public sealed record DocumentBranding(
    string CompanyName,
    string? TaxNumber,
    string? Address,
    string? Phone,
    string? Email,
    string? Website,
    string AccentColor,
    string? Footer,
    byte[]? Logo,
    string Language,
    string Currency);

/// <summary>Supplies the current branding (implemented by the Settings module).</summary>
public interface IDocumentBrandingSource
{
    Task<DocumentBranding> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>Fixed paper formats (PRINT-DOCUMENTS): users can't switch them per document.</summary>
public enum PaperFormat
{
    /// <summary>All business documents and reports.</summary>
    A4,

    /// <summary>POS receipt, kitchen ticket, till slips.</summary>
    Roll80,

    /// <summary>Product labels, 50 × 30 mm.</summary>
    Label,
}
