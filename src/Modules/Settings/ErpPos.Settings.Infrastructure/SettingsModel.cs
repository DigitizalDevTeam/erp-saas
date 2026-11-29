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
            e.Property(x => x.Address).HasMaxLength(300);
            e.Property(x => x.Phone).HasMaxLength(40);
            e.Property(x => x.Email).HasMaxLength(120);
            e.Property(x => x.Website).HasMaxLength(120);
            e.Property(x => x.DocumentFooter).HasMaxLength(500);
            e.Property(x => x.AccentColor).HasMaxLength(9).IsRequired();
            e.Property(x => x.LogoFile).HasMaxLength(100);
        });

        modelBuilder.Entity<EmailSettings>(e =>
        {
            e.ToTable("set_email");
            e.Property(x => x.Host).HasMaxLength(200);
            e.Property(x => x.UserName).HasMaxLength(200);
            e.Property(x => x.ProtectedPassword).HasMaxLength(2000);
            e.Property(x => x.FromAddress).HasMaxLength(200);
            e.Property(x => x.FromName).HasMaxLength(150);
        });

        modelBuilder.Entity<OutboxMessage>(e =>
        {
            e.ToTable("set_outbox");
            e.Property(x => x.To).HasMaxLength(500).IsRequired();
            e.Property(x => x.Subject).HasMaxLength(300).IsRequired();
            e.Property(x => x.Body).HasMaxLength(8000).IsRequired();
            e.Property(x => x.AttachmentName).HasMaxLength(200);
            e.Property(x => x.Attachment).HasColumnType("longblob");
            e.Property(x => x.SourceType).HasMaxLength(30);
            e.Property(x => x.LastError).HasMaxLength(500);
            e.Property(x => x.Status).HasConversion<int>();
            e.HasIndex(x => new { x.Status, x.NextAttemptUtc });
        });

        modelBuilder.Entity<TaxCode>(e =>
        {
            e.ToTable("set_tax_code");
            e.Property(x => x.Code).HasMaxLength(20).IsRequired();
            e.Property(x => x.Name).HasMaxLength(80).IsRequired();
            e.Property(x => x.RatePercent).HasPrecision(9, 4);
            e.Property(x => x.Kind).HasConversion<int>();
            e.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<SharedPrinter>(e =>
        {
            e.ToTable("set_shared_printer");
            e.Property(x => x.PrinterName).HasMaxLength(200).IsRequired();
            e.Property(x => x.Label).HasMaxLength(80).IsRequired();
            e.HasIndex(x => x.PrinterName).IsUnique();
        });

        modelBuilder.Entity<DevicePrinter>(e =>
        {
            e.ToTable("set_device_printer");
            e.Property(x => x.Slot).HasMaxLength(30).IsRequired();
            e.Property(x => x.PrinterName).HasMaxLength(200);
            e.HasIndex(x => new { x.PcDeviceId, x.Slot }).IsUnique();
        });

        modelBuilder.Entity<DocumentSeries>(e =>
        {
            e.ToTable("set_document_series");
            e.Property(x => x.DocumentType).HasMaxLength(40).IsRequired();
            e.Property(x => x.Prefix).HasMaxLength(20).IsRequired();
            // One series per type + fiscal year + till. Template rows have no year and no till.
            e.HasIndex(x => new { x.DocumentType, x.FiscalYear, x.TillId }).IsUnique();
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
