using Microsoft.EntityFrameworkCore;

namespace ErpPos.Platform.Data;

/// <summary>
/// Each module adds its own tables to the one database through this interface
/// (PLAN §2.2: one database, one table prefix per module, modules don't touch each other's tables).
/// </summary>
public interface IModuleModel
{
    /// <summary>Table prefix of the module, e.g. "set" (Settings), "iam" (Identity), "inv" (Inventory).</summary>
    string TablePrefix { get; }

    void Configure(ModelBuilder modelBuilder);
}
