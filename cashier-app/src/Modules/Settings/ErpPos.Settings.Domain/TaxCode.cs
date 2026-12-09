using ErpPos.SharedKernel;

namespace ErpPos.Settings.Domain;

/// <summary>Where a tax applies.</summary>
public enum TaxKind
{
    /// <summary>Sales (VAT charged to customers).</summary>
    Output = 0,

    /// <summary>Purchases (VAT paid to suppliers).</summary>
    Input = 1,

    /// <summary>Both sales and purchases.</summary>
    Both = 2,
}

/// <summary>
/// A tax rate (e.g. IVA 16%, Isento 0%). Products get a tax *group* of one or more codes later
/// (erp-saas allowed only one tax per product — spec P8). Accounting accounts are mapped per code
/// in the Account Mapping (ACCOUNTING §3.3).
/// </summary>
public sealed class TaxCode : Entity
{
    private TaxCode()
    {
    }

    public TaxCode(string code, string name, decimal ratePercent, TaxKind kind)
    {
        Update(code, name, ratePercent, kind, isActive: true);
    }

    public string Code { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    /// <summary>Rate in percent, e.g. 16.00.</summary>
    public decimal RatePercent { get; private set; }

    public TaxKind Kind { get; private set; }

    public bool IsActive { get; private set; }

    public void Update(string code, string name, decimal ratePercent, TaxKind kind, bool isActive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (ratePercent is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(ratePercent), "Tax rate must be between 0 and 100.");
        }

        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        RatePercent = ratePercent;
        Kind = kind;
        IsActive = isActive;
    }
}
