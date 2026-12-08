using ErpPos.Platform.Data;
using ErpPos.Treasury.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Treasury.Infrastructure;

public static class TreasuryModule
{
    public static IServiceCollection AddTreasuryModule(this IServiceCollection services)
    {
        services.AddSingleton<IModuleModel, TreasuryModel>();
        services.AddScoped<CashDesk>();
        services.AddScoped<ITreasuryGateway>(sp => sp.GetRequiredService<CashDesk>());
        services.AddScoped<TreasuryService>();
        services.AddScoped<PaymentsService>();
        services.AddScoped<TreasuryPrints>();
        return services;
    }
}
