namespace ErpPos.Settings.Contracts;

/// <summary>What other modules / the setup wizard may ask the Settings module (public contract).</summary>
public interface ISettingsSetup
{
    Task<bool> IsCompanyCreatedAsync(CancellationToken cancellationToken = default);

    Task<CompanySetupResult> CreateCompanyAsync(CompanySetupData data, CancellationToken cancellationToken = default);
}

public sealed record CompanySetupData(
    string CompanyName,
    string? TaxNumber,
    string BaseCurrency,
    string DocumentLanguage,
    string FirstBranchName,
    string TimeZoneId);

public sealed record CompanySetupResult(Guid CompanyId, Guid BranchId);

/// <summary>Branch lookups for other modules and pickers.</summary>
public interface IBranchDirectory
{
    Task<IReadOnlyList<BranchSummary>> ListActiveAsync(CancellationToken cancellationToken = default);
}

/// <summary>Tax codes for other modules (products, documents).</summary>
public interface ITaxDirectory
{
    Task<IReadOnlyList<TaxDto>> ListActiveAsync(CancellationToken cancellationToken = default);
}

public static class SettingsRoutes
{
    public const string Branches = "/api/v1/branches";
}

/// <summary>Branch list for pickers (login screen branch, reports filters…).</summary>
public sealed record BranchSummary(Guid Id, string Code, string Name, bool IsRetail, bool IsRestaurant);
