using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ErpPos.Platform.Data;

public static class DataRegistration
{
    /// <summary>MariaDB server version targeted by the bundled database (MySQL 8 works the same for development).</summary>
    public static readonly ServerVersion TargetServer = new MariaDbServerVersion(new Version(11, 4));

    public static void ConfigureDb(DbContextOptionsBuilder options, string connectionString, string migrationsAssembly) =>
        options
            .UseMySql(connectionString, TargetServer, my => my.MigrationsAssembly(migrationsAssembly))
            .UseSnakeCaseNamingConvention();

    public static IServiceCollection AddErpPosData(
        this IServiceCollection services, string connectionString, string migrationsAssembly)
    {
        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddScoped<ICurrentActor, SystemActor>();
        services.AddScoped<AuditInterceptor>();
        services.AddDbContext<ErpPosDbContext>((sp, options) =>
        {
            ConfigureDb(options, connectionString, migrationsAssembly);
            options.AddInterceptors(sp.GetRequiredService<AuditInterceptor>());
        });
        return services;
    }
}
