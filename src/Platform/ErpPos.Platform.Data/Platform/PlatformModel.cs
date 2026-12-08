using Microsoft.EntityFrameworkCore;

namespace ErpPos.Platform.Data.Platform;

/// <summary>Platform tables: prefix <c>sys_</c> (audit trail, notifications).</summary>
public sealed class PlatformModel : IModuleModel
{
    public string TablePrefix => "sys";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AuditEntry>(e =>
        {
            e.ToTable("sys_audit");
            e.Property(x => x.AtUtc).HasPrecision(6);
            e.Property(x => x.Module).HasMaxLength(40).IsRequired();
            e.Property(x => x.Action).HasMaxLength(60).IsRequired();
            e.Property(x => x.EntityType).HasMaxLength(80);
            e.Property(x => x.Summary).HasMaxLength(500);
            e.Property(x => x.Details).HasColumnType("longtext");
            e.HasIndex(x => x.AtUtc);
            e.HasIndex(x => new { x.EntityType, x.EntityId });
            e.HasIndex(x => x.UserId);
        });

        // ERP SaaS sync (POS-LAN-PLAN §6): cloud id → local id, and the pull cursor of each entity.
        modelBuilder.Entity<CloudMapEntry>(e =>
        {
            e.ToTable("sys_cloud_map");
            e.Property(x => x.Entity).HasMaxLength(40).IsRequired();
            e.HasIndex(x => new { x.Entity, x.CloudId }).IsUnique();
            e.HasIndex(x => new { x.Entity, x.LocalId });
        });

        modelBuilder.Entity<CloudCursor>(e =>
        {
            e.ToTable("sys_cloud_cursor");
            e.Property(x => x.Entity).HasMaxLength(40).IsRequired();
            e.Property(x => x.Cursor).HasMaxLength(60);
            e.Property(x => x.LastError).HasMaxLength(1000);
            e.HasIndex(x => x.Entity).IsUnique();
        });

        // Changes to send to ERP SaaS, written in the same transaction as the change (POS-LAN-PLAN §6.1).
        modelBuilder.Entity<SyncOutboxEntry>(e =>
        {
            e.ToTable("sys_sync_outbox");
            e.Property(x => x.Type).HasMaxLength(40).IsRequired();
            e.Property(x => x.LastError).HasMaxLength(1000);
            e.Property(x => x.NextAttemptAtUtc).HasPrecision(6);
            e.Property(x => x.AckedAtUtc).HasPrecision(6);
            e.HasIndex(x => new { x.Status, x.Seq });
            e.HasIndex(x => new { x.Type, x.AggregateId }).IsUnique(); // one event per change
        });

        modelBuilder.Entity<Notification>(e =>
        {
            e.ToTable("sys_notification");
            e.Property(x => x.AtUtc).HasPrecision(6);
            e.Property(x => x.ReadAtUtc).HasPrecision(6);
            e.Property(x => x.Kind).HasMaxLength(60).IsRequired();
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.Body).HasMaxLength(500);
            e.Property(x => x.Link).HasMaxLength(200);
            e.HasIndex(x => new { x.UserId, x.ReadAtUtc, x.AtUtc });
        });
    }
}
