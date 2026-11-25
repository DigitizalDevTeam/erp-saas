using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.Settings.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Settings.Infrastructure;

internal sealed class SettingsSetup(ErpPosDbContext db) : ISettingsSetup
{
    public Task<bool> IsCompanyCreatedAsync(CancellationToken cancellationToken = default) =>
        db.Set<Company>().AnyAsync(cancellationToken);

    public async Task<CompanySetupResult> CreateCompanyAsync(
        CompanySetupData data, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);

        var company = new Company(data.CompanyName, data.BaseCurrency, data.DocumentLanguage)
        {
            TaxNumber = string.IsNullOrWhiteSpace(data.TaxNumber) ? null : data.TaxNumber.Trim(),
        };
        var branch = new Branch(company.Id, "B01", data.FirstBranchName, data.TimeZoneId);

        db.Add(company);
        db.Add(branch);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CompanySetupResult(company.Id, branch.Id);
    }
}

internal sealed class BranchDirectory(ErpPosDbContext db) : IBranchDirectory
{
    public async Task<IReadOnlyList<BranchSummary>> ListActiveAsync(CancellationToken cancellationToken = default) =>
        await db.Set<Branch>().Where(b => b.IsActive && !b.IsDeleted).OrderBy(b => b.Name)
            .Select(b => new BranchSummary(b.Id, b.Code, b.Name, b.IsRetail, b.IsRestaurant))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
}

public static class SettingsModule
{
    public static IServiceCollection AddSettingsModule(this IServiceCollection services)
    {
        services.AddSingleton<IModuleModel, SettingsModel>();
        services.AddScoped<ISettingsSetup, SettingsSetup>();
        services.AddScoped<IBranchDirectory, BranchDirectory>();
        services.AddScoped<SettingsService>();
        services.AddScoped<PrinterService>();
        services.AddScoped<DevicePrinterService>();
        services.AddScoped<IDocumentNumbering, DocumentNumbering>();
        services.AddScoped<ErpPos.Platform.Documents.IDocumentBrandingSource, BrandingSource>();
        return services;
    }
}
