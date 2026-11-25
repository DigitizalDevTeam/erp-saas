using ErpPos.SharedKernel;

namespace ErpPos.Settings.Domain;

/// <summary>
/// The company of this installation (one per install; PLAN §3.0). Replaces erp-saas's
/// owner-user + key/value settings stored under created_by = 1 (AUDIT D3).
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

    /// <summary>ISO 4217 code, e.g. MZN.</summary>
    public string BaseCurrency { get; private set; } = "MZN";

    /// <summary>Language of printed documents ("pt" or "en"), separate from each user's UI language.</summary>
    public string DocumentLanguage { get; set; } = "pt";

    public void Rename(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }
}
