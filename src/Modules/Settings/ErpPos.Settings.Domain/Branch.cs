using ErpPos.SharedKernel;

namespace ErpPos.Settings.Domain;

/// <summary>
/// A shop / restaurant location. Retail and restaurant are flags (a branch can be both),
/// replacing erp-saas's single <c>pos_type</c>. The business date of documents uses the
/// branch time zone (AUDIT E5).
/// </summary>
public sealed class Branch : Entity
{
    private Branch()
    {
    }

    public Branch(Guid companyId, string code, string name, string timeZoneId)
    {
        CompanyId = companyId;
        Code = code.Trim().ToUpperInvariant();
        Rename(name);
        TimeZoneId = timeZoneId;
        IsRetail = true;
        IsRestaurant = true; // the cashier app has both POS screens; erp-saas pos_type sets it on sync (P1)
        IsActive = true;
    }

    public string Code { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public string? Address { get; set; }

    /// <summary>Windows/IANA time zone ID, e.g. "South Africa Standard Time" (Maputo, UTC+2).</summary>
    public string TimeZoneId { get; private set; } = "UTC";

    public bool IsRetail { get; set; }

    public bool IsRestaurant { get; set; }

    public bool IsActive { get; set; }

    public void Update(string name, string? address, string timeZoneId, bool isRetail, bool isRestaurant, bool isActive)
    {
        Rename(name);
        Address = string.IsNullOrWhiteSpace(address) ? null : address.Trim();
        TimeZoneId = string.IsNullOrWhiteSpace(timeZoneId) ? TimeZoneId : timeZoneId;
        IsRetail = isRetail;
        IsRestaurant = isRestaurant;
        IsActive = isActive;
    }

    public void Rename(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }
}
