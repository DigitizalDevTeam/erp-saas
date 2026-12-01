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

        ConfigurePayroll(modelBuilder);
        ConfigureTime(modelBuilder);
    }

    private static void ConfigureTime(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Employee>(e => e.Property(x => x.WorkSchedule).HasConversion<int>());
        modelBuilder.Entity<TimeSettings>(e => e.ToTable("hrm_time_settings"));

        modelBuilder.Entity<WeeklyShift>(e =>
        {
            e.ToTable("hrm_weekly_shift");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Day).HasConversion<int>();
            e.Property(x => x.Code).HasMaxLength(20);
            e.HasIndex(x => x.EmployeeId);
            e.HasOne<Employee>().WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Attendance>(e =>
        {
            e.ToTable("hrm_attendance");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.Source).HasConversion<int>();
            e.Property(x => x.Note).HasMaxLength(300);
            e.HasIndex(x => new { x.EmployeeId, x.Date });
            e.HasIndex(x => x.Date);
            e.HasOne<Employee>().WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LeaveType>(e =>
        {
            e.ToTable("hrm_leave_type");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Name).HasMaxLength(80).IsRequired();
        });

        modelBuilder.Entity<LeaveRequest>(e =>
        {
            e.ToTable("hrm_leave");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.Reason).HasMaxLength(500);
            e.Property(x => x.Remark).HasMaxLength(500);
            e.HasIndex(x => new { x.EmployeeId, x.Start });
            e.HasOne<Employee>().WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<LeaveType>().WithMany().HasForeignKey(x => x.LeaveTypeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Holiday>(e =>
        {
            e.ToTable("hrm_holiday");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Occasion).HasMaxLength(120).IsRequired();
            e.HasIndex(x => x.Date);
        });
    }

    private static void ConfigurePayroll(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Employee>(e =>
        {
            e.Property(x => x.BasicSalary).HasPrecision(18, 2);
            e.HasIndex(x => x.CostCentreId);
        });

        modelBuilder.Entity<PayComponent>(e =>
        {
            e.ToTable("hrm_pay_component");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Kind).HasConversion<int>();
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Amount).HasPrecision(18, 4);
            e.Property(x => x.Days).HasPrecision(9, 2);
            e.Property(x => x.Hours).HasPrecision(9, 2);
            e.Property(x => x.Rate).HasPrecision(18, 4);
            e.HasIndex(x => x.EmployeeId);
            e.HasOne<Employee>().WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<EmployeeLoan>(e =>
        {
            e.ToTable("hrm_loan");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Principal).HasPrecision(18, 2);
            e.Property(x => x.Installment).HasPrecision(18, 2);
            e.Property(x => x.Repaid).HasPrecision(18, 2);
            e.Ignore(x => x.Outstanding);
            e.HasIndex(x => x.EmployeeId);
            e.HasOne<Employee>().WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<IrpsTableRow>(e =>
        {
            e.ToTable("hrm_irps_table");
            foreach (var p in new[] { nameof(IrpsTableRow.SalaryFrom), nameof(IrpsTableRow.Base0), nameof(IrpsTableRow.Base1), nameof(IrpsTableRow.Base2),
                         nameof(IrpsTableRow.Base3), nameof(IrpsTableRow.Base4Plus) })
            {
                e.Property(p).HasPrecision(18, 2);
            }

            e.Property(x => x.Coefficient).HasPrecision(9, 4);
            e.HasIndex(x => new { x.ValidFrom, x.SalaryFrom }).IsUnique();
        });

        modelBuilder.Entity<PayrollSettings>(e =>
        {
            e.ToTable("hrm_payroll_settings");
            e.Property(x => x.Burden).HasConversion<int>();
            e.Property(x => x.InssEmployeePct).HasPrecision(9, 4);
            e.Property(x => x.InssEmployerPct).HasPrecision(9, 4);
        });

        modelBuilder.Entity<PayrollRun>(e =>
        {
            e.ToTable("hrm_payroll_run");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.Number).HasMaxLength(30);
            foreach (var p in new[] { nameof(PayrollRun.Gross), nameof(PayrollRun.Net), nameof(PayrollRun.Irps), nameof(PayrollRun.InssEmployee),
                         nameof(PayrollRun.InssEmployer), nameof(PayrollRun.CompanyCovered) })
            {
                e.Property(p).HasPrecision(18, 2);
            }

            e.HasIndex(x => x.Period);
        });

        modelBuilder.Entity<Payslip>(e =>
        {
            e.ToTable("hrm_payslip");
            e.HasQueryFilter(x => !x.IsDeleted);
            foreach (var p in new[] { nameof(Payslip.Basic), nameof(Payslip.Gross), nameof(Payslip.Loans), nameof(Payslip.Deductions), nameof(Payslip.Irps),
                         nameof(Payslip.InssEmployee), nameof(Payslip.InssEmployer), nameof(Payslip.CompanyCovered), nameof(Payslip.Net) })
            {
                e.Property(p).HasPrecision(18, 2);
            }

            e.HasIndex(x => x.RunId);
            e.HasIndex(x => x.EmployeeId);
            e.HasOne<PayrollRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Employee>().WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PayslipLine>(e =>
        {
            e.ToTable("hrm_payslip_line");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.HasIndex(x => x.PayslipId);
            e.HasOne<Payslip>().WithMany().HasForeignKey(x => x.PayslipId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
