using ErpPos.Platform.Data;
using ErpPos.Purchases.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Purchases.Infrastructure;

/// <summary>Purchases tables, prefix <c>pur_</c>: vendors and their account, one document model (header / lines / taxes), supplier payments.</summary>
public sealed class PurchasesModel : IModuleModel
{
    public string TablePrefix => "pur";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Vendor>(e =>
        {
            e.ToTable("pur_vendor");
            e.Property(x => x.Code).HasMaxLength(20).IsRequired();
            e.Property(x => x.Name).HasMaxLength(150).IsRequired();
            e.Property(x => x.TaxNumber).HasMaxLength(30);
            e.Property(x => x.Phone).HasMaxLength(40);
            e.Property(x => x.Email).HasMaxLength(120);
            e.Property(x => x.Address).HasMaxLength(300);
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.Name);
        });

        modelBuilder.Entity<PurchaseDocument>(e =>
        {
            e.ToTable("pur_document");
            e.HasQueryFilter(x => !x.IsDeleted); // deleted drafts (deletes are soft)
            e.Property(x => x.Type).HasConversion<int>();
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.Number).HasMaxLength(30);
            e.Property(x => x.SupplierReference).HasMaxLength(60);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.VoidReason).HasMaxLength(300);
            e.Ignore(x => x.PayableSign);
            e.HasIndex(x => new { x.Type, x.Status, x.Date });
            e.HasIndex(x => new { x.VendorId, x.Date });
            e.HasIndex(x => x.SourceDocumentId);
            e.HasIndex(x => x.Number);
            e.HasOne<Vendor>().WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PurchaseLine>(e =>
        {
            e.ToTable("pur_line");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Description).HasMaxLength(200).IsRequired();
            e.Property(x => x.Qty).HasPrecision(19, 6);
            e.Property(x => x.LotNo).HasMaxLength(40);
            e.Property(x => x.Serials).HasMaxLength(4000);
            e.HasIndex(x => x.DocumentId);
            e.HasIndex(x => x.SourceLineId);
            e.HasOne<PurchaseDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PurchaseTax>(e =>
        {
            e.ToTable("pur_tax");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Code).HasMaxLength(20).IsRequired();
            e.HasIndex(x => x.DocumentId);
            e.HasIndex(x => x.LineId);
        });

        modelBuilder.Entity<VendorEntry>(e =>
        {
            e.ToTable("pur_vendor_entry");
            e.Property(x => x.SourceType).HasMaxLength(30).IsRequired();
            e.Property(x => x.Number).HasMaxLength(30).IsRequired();
            e.HasIndex(x => new { x.VendorId, x.Date });
            e.HasIndex(x => new { x.SourceType, x.SourceId });
        });

        modelBuilder.Entity<SupplierPayment>(e =>
        {
            e.ToTable("pur_payment");
            e.Property(x => x.Number).HasMaxLength(30).IsRequired();
            e.Property(x => x.Reference).HasMaxLength(100);
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasIndex(x => new { x.VendorId, x.Date });
            e.HasIndex(x => x.Number).IsUnique();
        });

        modelBuilder.Entity<ExpenseCategory>(e =>
        {
            e.ToTable("pur_expense_category");
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.Name);
        });

        modelBuilder.Entity<Expense>(e =>
        {
            e.ToTable("pur_expense");
            e.Property(x => x.Number).HasMaxLength(30).IsRequired();
            e.Property(x => x.Description).HasMaxLength(200).IsRequired();
            e.Property(x => x.Reference).HasMaxLength(60);
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.VoidReason).HasMaxLength(300);
            e.HasIndex(x => x.Date);
            e.HasIndex(x => x.CategoryId);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasOne<ExpenseCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PaymentAllocation>(e =>
        {
            e.ToTable("pur_payment_allocation");
            e.HasIndex(x => x.PaymentId);
            e.HasIndex(x => x.DocumentId);
        });
    }
}
