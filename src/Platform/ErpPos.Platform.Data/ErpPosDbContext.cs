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
