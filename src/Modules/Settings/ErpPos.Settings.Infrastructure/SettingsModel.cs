using ErpPos.Platform.Data;
using ErpPos.Settings.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Settings.Infrastructure;

/// <summary>Settings tables: prefix <c>set_</c>.</summary>
public sealed class SettingsModel : IModuleModel
{
    public string TablePrefix => "set";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Company>(e =>
        {
            e.ToTable("set_company");
            e.Property(x => x.Name).HasMaxLength(150).IsRequired();
            e.Property(x => x.TaxNumber).HasMaxLength(30);
            e.Property(x => x.BaseCurrency).HasMaxLength(3).IsFixedLength().IsRequired();
            e.Property(x => x.DocumentLanguage).HasMaxLength(10).IsRequired();
        });

        modelBuilder.Entity<Branch>(e =>
        {
            e.ToTable("set_branch");
            e.Property(x => x.Code).HasMaxLength(10).IsRequired();
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Address).HasMaxLength(300);
            e.Property(x => x.TimeZoneId).HasMaxLength(64).IsRequired();
            e.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
            e.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
