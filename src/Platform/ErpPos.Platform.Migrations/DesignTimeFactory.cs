using ErpPos.Identity.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Settings.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ErpPos.Platform.Migrations;

/// <summary>
/// Used only by `dotnet ef migrations add`. Lists every module model, so one migration set
/// covers the whole database. Add each new module's model here and in the Hub.
/// </summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<ErpPosDbContext>
{
    public static IReadOnlyList<IModuleModel> AllModules { get; } =
    [
        new SettingsModel(),
        new IdentityModel(),
        new ErpPos.Platform.Data.Platform.PlatformModel(),
        new ErpPos.Hrm.Infrastructure.HrmModel(),
        new ErpPos.Inventory.Infrastructure.InventoryModel(),
        new ErpPos.Sales.Infrastructure.SalesModel(),
        new ErpPos.Treasury.Infrastructure.TreasuryModel(),
        new ErpPos.Accounting.Infrastructure.AccountingModel(),
        new ErpPos.Purchases.Infrastructure.PurchasesModel(),
    ];

    public ErpPosDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ERPPOS_DB")
            ?? "Server=127.0.0.1;Port=3306;Database=erppos_dev;User=root;Password=;";
        var options = new DbContextOptionsBuilder<ErpPosDbContext>();
        DataRegistration.ConfigureDb(options, connection, typeof(DesignTimeFactory).Assembly.GetName().Name!);
        return new ErpPosDbContext(options.Options, AllModules);
    }
}
