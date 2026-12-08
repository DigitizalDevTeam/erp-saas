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
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudImporter, DiningAreaCloudImporter>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudImporter, DiningTableCloudImporter>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudEventSource, SalesCloudEvents>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudStockWindow, SalesStockWindow>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudImporter, PriceLevelCloudImporter>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudImporter, CustomerCloudImporter>();
        services.AddScoped<PosSaleService>();
        services.AddScoped<PosPrints>();
        services.AddScoped<InvoiceService>();
        services.AddScoped<PosCatalogService>();
        services.AddScoped<ShiftService>();
        services.AddScoped<ShiftPrints>();
        services.AddScoped<RestaurantService>();
        services.AddScoped<RestaurantPrints>();
        return services;
    }
}
