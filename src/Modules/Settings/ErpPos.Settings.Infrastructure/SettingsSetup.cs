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

public static class SettingsModule
{
    public static IServiceCollection AddSettingsModule(this IServiceCollection services)
    {
        services.AddSingleton<IModuleModel, SettingsModel>();
        services.AddScoped<ISettingsSetup, SettingsSetup>();
        return services;
    }
}
