using ErpPos.Platform.Data;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Accounting.Infrastructure;

public static class AccountingModule
{
    public static IServiceCollection AddAccountingModule(this IServiceCollection services)
    {
        services.AddSingleton<IModuleModel, AccountingModel>();
        services.AddScoped<ISaveHook, PostingHook>();
        services.AddScoped<AccountingService>();
        services.AddScoped<VatService>();
        services.AddScoped<FiscalService>();
        services.AddScoped<StatementsService>();
        services.AddScoped<ReconciliationService>();
        services.AddScoped<RecurringService>();
        services.AddScoped<FixedAssetService>();
        services.AddScoped<CashForecastService>();
        services.AddScoped<CostCentreService>();
        services.AddScoped<AssetPrints>();
        return services;
    }
}
