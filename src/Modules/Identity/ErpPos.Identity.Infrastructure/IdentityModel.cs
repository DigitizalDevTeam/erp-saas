using ErpPos.Identity.Domain;
using ErpPos.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Identity.Infrastructure;

/// <summary>Identity tables: prefix <c>iam_</c>.</summary>
public sealed class IdentityModel : IModuleModel
{
    public string TablePrefix => "iam";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(e =>
        {
            e.ToTable("iam_user");
            e.Property(x => x.DisplayName).HasMaxLength(100).IsRequired();
            e.Property(x => x.Initials).HasMaxLength(4).IsRequired();
            e.Property(x => x.PinHash).HasMaxLength(200).IsRequired();
            e.Property(x => x.Email).HasMaxLength(191);
            e.Property(x => x.PasswordHash).HasMaxLength(200);
            e.HasIndex(x => x.Email);
            e.Property(x => x.Language).HasMaxLength(10).IsRequired();
            e.Property(x => x.PinChangedAtUtc).HasPrecision(6);
            e.Property(x => x.LockedUntilUtc).HasPrecision(6);
            e.Property(x => x.LastLoginAtUtc).HasPrecision(6);
            e.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<Role>(e =>
        {
            e.ToTable("iam_role");
            e.Property(x => x.Code).HasMaxLength(40).IsRequired();
            e.Property(x => x.Name).HasMaxLength(80).IsRequired();
            e.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<UserRole>(e =>
        {
            e.ToTable("iam_user_role");
            e.HasKey(x => new { x.UserId, x.RoleId });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Role>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UserBranch>(e =>
        {
            e.ToTable("iam_user_branch");
            e.HasKey(x => new { x.UserId, x.BranchId });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            // BranchId points at set_branch; the FK is added in the migration only by ID (no cross-module navigation).
            e.HasIndex(x => x.BranchId);
        });

        modelBuilder.Entity<Device>(e =>
        {
            e.ToTable("iam_device");
            e.Property(x => x.Name).HasMaxLength(80).IsRequired();
            e.Property(x => x.MachineName).HasMaxLength(80).IsRequired();
            e.Property(x => x.KeyHash).HasMaxLength(200).IsRequired();
            e.Property(x => x.Kind).HasConversion<int>();
            e.Property(x => x.PairedAtUtc).HasPrecision(6);
            e.Property(x => x.LastSeenAtUtc).HasPrecision(6);
            e.Property(x => x.RevokedAtUtc).HasPrecision(6);
        });

        modelBuilder.Entity<RolePermissionGrant>(e =>
        {
            e.ToTable("iam_role_permission");
            e.HasKey(x => new { x.RoleId, x.PermissionCode });
            e.Property(x => x.PermissionCode).HasMaxLength(80);
            e.HasOne<Role>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Approval>(e =>
        {
            e.ToTable("iam_approval");
            e.Property(x => x.ActionCode).HasMaxLength(80).IsRequired();
            e.Property(x => x.TargetType).HasMaxLength(40);
            e.Property(x => x.Reason).HasMaxLength(500);
            e.Property(x => x.ApprovedAtUtc).HasPrecision(6);
            e.Property(x => x.UsedAtUtc).HasPrecision(6);
            e.HasIndex(x => new { x.ActionCode, x.ApprovedAtUtc });
        });

        modelBuilder.Entity<RecoveryKey>(e =>
        {
            e.ToTable("iam_recovery_key");
            e.Property(x => x.KeyHash).HasMaxLength(200).IsRequired();
            e.Property(x => x.UsedAtUtc).HasPrecision(6);
        });
    }
}
