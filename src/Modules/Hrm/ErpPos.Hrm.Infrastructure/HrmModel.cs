using ErpPos.Hrm.Domain;
using ErpPos.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Hrm.Infrastructure;

/// <summary>HRM tables: prefix <c>hrm_</c>.</summary>
public sealed class HrmModel : IModuleModel
{
    public string TablePrefix => "hrm";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Department>(e =>
        {
            e.ToTable("hrm_department");
            e.Property(x => x.Name).HasMaxLength(80).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<Designation>(e =>
        {
            e.ToTable("hrm_designation");
            e.Property(x => x.Name).HasMaxLength(80).IsRequired();
            e.HasIndex(x => new { x.DepartmentId, x.Name }).IsUnique();
            e.HasOne<Department>().WithMany().HasForeignKey(x => x.DepartmentId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<EmployeeDocumentType>(e =>
        {
            e.ToTable("hrm_document_type");
            e.Property(x => x.Name).HasMaxLength(80).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<Employee>(e =>
        {
            e.ToTable("hrm_employee");
            e.Property(x => x.Code).HasMaxLength(20).IsRequired();
            e.Property(x => x.FullName).HasMaxLength(150).IsRequired();
            e.Property(x => x.Gender).HasConversion<int>();
            e.Property(x => x.Phone).HasMaxLength(40);
            e.Property(x => x.Email).HasMaxLength(120);
            e.Property(x => x.Address).HasMaxLength(300);
            e.Property(x => x.TaxNumber).HasMaxLength(20);
            e.Property(x => x.SocialSecurityNumber).HasMaxLength(30);
            e.Property(x => x.IdDocumentNumber).HasMaxLength(30);
            e.Property(x => x.BiometricId).HasMaxLength(30);
            e.Property(x => x.BankName).HasMaxLength(80);
            e.Property(x => x.BankBranch).HasMaxLength(80);
            e.Property(x => x.AccountHolder).HasMaxLength(150);
            e.Property(x => x.AccountNumber).HasMaxLength(40);
            e.Property(x => x.Nib).HasMaxLength(34);
            e.Property(x => x.Notes).HasMaxLength(1000);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.FullName);
            e.HasIndex(x => x.BranchId);

            // One employee per login user. MariaDB unique indexes allow many NULLs.
            e.HasIndex(x => x.UserId).IsUnique();
            e.HasOne<Department>().WithMany().HasForeignKey(x => x.DepartmentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Designation>().WithMany().HasForeignKey(x => x.DesignationId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<EmployeeDocument>(e =>
        {
            e.ToTable("hrm_employee_document");
            e.Property(x => x.StoredFile).HasMaxLength(100).IsRequired();
            e.Property(x => x.OriginalName).HasMaxLength(200).IsRequired();
            e.Property(x => x.ContentType).HasMaxLength(60).IsRequired();
            e.HasIndex(x => x.EmployeeId);
            e.HasOne<Employee>().WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<EmployeeDocumentType>().WithMany().HasForeignKey(x => x.DocumentTypeId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
