using ErpPos.Platform.Data;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Sales.Infrastructure;

public static class SalesModule
{
    public static IServiceCollection AddSalesModule(this IServiceCollection services)
    {
        services.AddSingleton<IModuleModel, SalesModel>();
        services.AddScoped<SalesSetupService>();
        services.AddScoped<CustomerService>();
        services.AddScoped<PosSaleService>();
        services.AddScoped<PosPrints>();
        services.AddScoped<InvoiceService>();
        services.AddScoped<SalesDocService>();
        services.AddScoped<BillingService>();
        services.AddScoped<SalesDocPrints>();
        services.AddScoped<SalesTargetService>();
        services.AddScoped<PosCatalogService>();
        services.AddScoped<ShiftService>();
        services.AddScoped<ShiftPrints>();
        services.AddScoped<RestaurantService>();
        services.AddScoped<RestaurantReportService>();
        services.AddScoped<RestaurantPrints>();
        return services;
    }
}
