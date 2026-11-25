using ErpPos.SharedKernel;

namespace ErpPos.Settings.Domain;

/// <summary>
/// The company of this installation (one per install; PLAN §3.0). Replaces erp-saas's
/// owner-user + key/value settings stored under created_by = 1 (AUDIT D3). Also holds the one
/// document branding used by every printed document (PRINT-DOCUMENTS: no per-document templates).
/// </summary>
public sealed class Company : Entity
{
    private Company()
    {
    }

    public Company(string name, string baseCurrency, string documentLanguage)
    {
        Rename(name);
        BaseCurrency = baseCurrency.Trim().ToUpperInvariant();
        DocumentLanguage = documentLanguage;
        CompanyId = Id;
    }

    public string Name { get; private set; } = string.Empty;

    /// <summary>NUIT / tax number printed on documents.</summary>
    public string? TaxNumber { get; set; }

    public string? Address { get; set; }

    public string? Phone { get; set; }

    public string? Email { get; set; }

    public string? Website { get; set; }

    /// <summary>ISO 4217 code, e.g. MZN. Fixed after setup (all amounts depend on it).</summary>
    public string BaseCurrency { get; private set; } = "MZN";

    /// <summary>Language of printed documents ("pt" or "en"), separate from each user's UI language.</summary>
    public string DocumentLanguage { get; set; } = "pt";

    /// <summary>Footer text on every document (legal text, thank-you note).</summary>
    public string? DocumentFooter { get; set; }

    /// <summary>One accent colour for A4 documents, e.g. "#1F4E79".</summary>
    public string AccentColor { get; set; } = "#1F4E79";

    /// <summary>File name of the document logo in the server file store (null = no logo).</summary>
    public string? LogoFile { get; set; }

    public void Rename(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }
}
