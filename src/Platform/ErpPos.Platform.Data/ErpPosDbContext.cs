using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Platform.Data;

/// <summary>
/// The one database of the installation (MariaDB on the server PC). Only the Hub uses it.
/// Tables come from the modules (<see cref="IModuleModel"/>); conventions here apply to all of them.
/// </summary>
public sealed class ErpPosDbContext(DbContextOptions<ErpPosDbContext> options, IEnumerable<IModuleModel> modules)
    : DbContext(options)
{
    private readonly IReadOnlyList<IModuleModel> _modules = modules.ToList();

    /// <summary>Identifies the loaded module set for the model cache.</summary>
    internal string ModuleKey => string.Join("|", _modules.Select(m => m.GetType().FullName).Order(StringComparer.Ordinal));

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        optionsBuilder.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, ModuleSetCacheKeyFactory>();
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Money by default; quantities override to (19,6) in their module configuration (PLAN §3.0).
        configurationBuilder.Properties<decimal>().HavePrecision(19, Money.StoragePrecision);
        configurationBuilder.Properties<string>().HaveMaxLength(200);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (var module in _modules)
        {
            module.Configure(modelBuilder);
        }

        // Shared columns of every record (PLAN §3.1).
        foreach (var entityType in modelBuilder.Model.GetEntityTypes()
                     .Where(t => typeof(Entity).IsAssignableFrom(t.ClrType)))
        {
            var entity = modelBuilder.Entity(entityType.ClrType);
            entity.HasKey(nameof(Entity.Id));
            entity.Property(nameof(Entity.Id)).ValueGeneratedNever();
            entity.Property(nameof(Entity.Version)).IsConcurrencyToken();
            entity.Property(nameof(Entity.CreatedAtUtc)).HasPrecision(6);
            entity.Property(nameof(Entity.UpdatedAtUtc)).HasPrecision(6);
        }
    }
}

/// <summary>
/// EF caches one model per context type; the model here depends on which modules are loaded
/// (a module's tests load only that module), so the module list is part of the cache key.
/// </summary>
internal sealed class ModuleSetCacheKeyFactory : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) =>
        context is ErpPosDbContext erp ? (erp.ModuleKey, designTime) : (object)(context.GetType(), designTime);
}
