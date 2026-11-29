using ErpPos.Platform.Data;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Purchases.Infrastructure;

public static class PurchasesModule
{
    public static IServiceCollection AddPurchasesModule(this IServiceCollection services)
    {
        services.AddSingleton<IModuleModel, PurchasesModel>();
        services.AddScoped<PurchaseService>();
        services.AddScoped<PurchasePrints>();
        services.AddScoped<ExpenseService>();
        return services;
    }
}
