using ErpPos.Platform.Data;
using ErpPos.Sales.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Infrastructure;

/// <summary>Sales tables: prefix <c>sal_</c> (customers, prices, payment methods) and <c>pos_</c> (tills, POS documents).</summary>
public sealed class SalesModel : IModuleModel
{
    public string TablePrefix => "sal";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PaymentMethod>(e =>
        {
            e.ToTable("sal_payment_method");
            e.Property(x => x.Code).HasMaxLength(20).IsRequired();
            e.Property(x => x.Name).HasMaxLength(60).IsRequired();
            e.Property(x => x.Kind).HasConversion<int>();
            e.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<PriceLevel>(e =>
        {
            e.ToTable("sal_price_level");
            e.Property(x => x.Name).HasMaxLength(60).IsRequired();
            e.Property(x => x.Kind).HasConversion<int>();
            e.Property(x => x.Value).HasPrecision(19, 4);
        });

        modelBuilder.Entity<BranchPrice>(e =>
        {
            e.ToTable("sal_branch_price");
            e.Property(x => x.Price).HasPrecision(19, 4);
            e.HasIndex(x => new { x.BranchId, x.ProductId, x.VariantId }).IsUnique();
            e.HasIndex(x => x.ProductId);
        });

        modelBuilder.Entity<Customer>(e =>
        {
            e.ToTable("sal_customer");
            e.Property(x => x.Code).HasMaxLength(20).IsRequired();
            e.Property(x => x.Name).HasMaxLength(150).IsRequired();
            e.Property(x => x.TaxNumber).HasMaxLength(30);
            e.Property(x => x.Phone).HasMaxLength(40);
            e.Property(x => x.Email).HasMaxLength(120);
            e.Property(x => x.Address).HasMaxLength(250);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.CreditLimit).HasPrecision(19, 4);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.Name);
            e.HasIndex(x => x.TaxNumber);
            e.HasOne<PriceLevel>().WithMany().HasForeignKey(x => x.PriceLevelId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerEntry>(e =>
        {
            e.ToTable("sal_customer_entry");
            e.Property(x => x.SourceType).HasMaxLength(30).IsRequired();
            e.Property(x => x.Number).HasMaxLength(30).IsRequired();
            e.Property(x => x.Debit).HasPrecision(19, 4);
            e.Property(x => x.Credit).HasPrecision(19, 4);
            e.HasIndex(x => new { x.CustomerId, x.Date });
            e.HasIndex(x => new { x.SourceType, x.SourceId });
            e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Till>(e =>
        {
            e.ToTable("pos_till");
            e.Property(x => x.Code).HasMaxLength(10).IsRequired();
            e.Property(x => x.Name).HasMaxLength(60).IsRequired();
            e.HasIndex(x => x.PairedDeviceId).IsUnique();
            e.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<PosSettings>(e => e.ToTable("pos_settings"));

        modelBuilder.Entity<SalesDocument>(e =>
        {
            e.ToTable("sal_document");
            e.HasQueryFilter(x => !x.IsDeleted); // deleted drafts (deletes are soft)
            e.Property(x => x.Type).HasConversion<int>();
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.Number).HasMaxLength(30);
            e.Property(x => x.CustomerReference).HasMaxLength(60);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.VoidReason).HasMaxLength(300);
            e.Ignore(x => x.ReceivableSign);
            e.HasIndex(x => new { x.Type, x.Status, x.Date });
            e.HasIndex(x => new { x.CustomerId, x.Date });
            e.HasIndex(x => x.SourceDocumentId);
            e.HasIndex(x => x.Number);
        });

        modelBuilder.Entity<SalesDocLine>(e =>
        {
            e.ToTable("sal_document_line");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Description).HasMaxLength(200).IsRequired();
            e.Property(x => x.Qty).HasPrecision(19, 6);
            e.HasIndex(x => x.DocumentId);
            e.HasIndex(x => x.SourceLineId);
        });

        modelBuilder.Entity<SalesDocTax>(e =>
        {
            e.ToTable("sal_document_tax");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Code).HasMaxLength(20).IsRequired();
            e.HasIndex(x => x.DocumentId);
        });

        modelBuilder.Entity<CustomerReceipt>(e =>
        {
            e.ToTable("sal_receipt");
            e.Property(x => x.Number).HasMaxLength(30).IsRequired();
            e.Property(x => x.Reference).HasMaxLength(100);
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasIndex(x => new { x.CustomerId, x.Date });
            e.HasIndex(x => x.Number).IsUnique();
        });

        modelBuilder.Entity<SalesTarget>(e =>
        {
            e.ToTable("sal_target");
            e.HasIndex(x => new { x.Year, x.Month, x.BranchId });
        });

        // ---- recurring billing ----
        modelBuilder.Entity<BillingContract>(e =>
        {
            e.ToTable("sal_billing_contract");
            e.Property(x => x.Number).HasMaxLength(30);
            e.Property(x => x.Title).HasMaxLength(150);
            e.Property(x => x.Note).HasMaxLength(1000);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => new { x.Status, x.NextDate });
        });

        modelBuilder.Entity<BillingContractLine>(e =>
        {
            e.ToTable("sal_billing_line");
            e.HasQueryFilter(x => !x.IsDeleted); // lines are replaced when the contract is saved
            e.Property(x => x.Description).HasMaxLength(250);
            e.Property(x => x.Qty).HasPrecision(19, 6);
            e.Property(x => x.UnitPrice).HasPrecision(19, 4);
            e.HasIndex(x => x.ContractId);
        });

        modelBuilder.Entity<BillingOccurrence>(e =>
        {
            e.ToTable("sal_billing_occurrence");
            e.Property(x => x.DocumentNumber).HasMaxLength(40);
            e.Property(x => x.Total).HasPrecision(19, 4);
            e.HasIndex(x => new { x.ContractId, x.PeriodStart }).IsUnique();
        });

        modelBuilder.Entity<ReceiptAllocation>(e =>
        {
            e.ToTable("sal_receipt_allocation");
            e.HasIndex(x => x.ReceiptId);
            e.HasIndex(x => x.DocumentId);
        });

        modelBuilder.Entity<Invoice>(e =>
        {
            e.ToTable("sal_invoice");
            e.Property(x => x.Kind).HasConversion<int>();
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.Number).HasMaxLength(30).IsRequired();
            e.Property(x => x.SaleNumber).HasMaxLength(30).IsRequired();
            e.Property(x => x.CustomerName).HasMaxLength(150).IsRequired();
            e.Property(x => x.CustomerTaxNumber).HasMaxLength(30);
            e.Property(x => x.CustomerAddress).HasMaxLength(300);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => x.SaleId).IsUnique();
            e.HasIndex(x => new { x.CustomerId, x.Date });
            e.HasIndex(x => x.Date);
        });

        modelBuilder.Entity<DiningArea>(e =>
        {
            e.ToTable("pos_area");
            e.Property(x => x.Name).HasMaxLength(60).IsRequired();
            e.HasIndex(x => x.BranchId);
        });

        modelBuilder.Entity<DiningTable>(e =>
        {
            e.ToTable("pos_table");
            e.Property(x => x.Name).HasMaxLength(30).IsRequired();
            e.HasIndex(x => new { x.BranchId, x.AreaId });
            e.HasOne<DiningArea>().WithMany().HasForeignKey(x => x.AreaId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TableOrder>(e =>
        {
            e.ToTable("pos_order");
            e.Property(x => x.Number).HasMaxLength(20).IsRequired();
            e.Property(x => x.Type).HasConversion<int>();
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.CustomerName).HasMaxLength(150);
            e.Property(x => x.CustomerPhone).HasMaxLength(40);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.CancelReason).HasMaxLength(500);
            e.HasIndex(x => new { x.BranchId, x.Status });
            e.HasIndex(x => new { x.TableId, x.Status });
        });

        modelBuilder.Entity<TableOrderLine>(e =>
        {
            e.ToTable("pos_order_line");
            e.Property(x => x.Description).HasMaxLength(250).IsRequired();
            e.Property(x => x.Qty).HasPrecision(19, 6);
            e.Property(x => x.UnitPrice).HasPrecision(19, 4);
            e.Property(x => x.CostAmount).HasPrecision(19, 4);
            e.Property(x => x.StockShare).HasPrecision(19, 8);
            e.Property(x => x.TaxRate).HasPrecision(9, 4);
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.Note).HasMaxLength(250);
            e.Property(x => x.VoidReason).HasMaxLength(500);
            e.Property(x => x.OptionsJson).HasMaxLength(4000);
            e.HasIndex(x => x.OrderId);
            e.HasIndex(x => x.Status);
            e.HasOne<TableOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PosSale>(e =>
        {
            e.ToTable("pos_sale");
            e.Property(x => x.StockSourceType).HasMaxLength(30);
            e.Property(x => x.Number).HasMaxLength(30).IsRequired();
            e.Property(x => x.DocumentType).HasConversion<int>();
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.VoidReason).HasMaxLength(300);
            foreach (var p in new[] { nameof(PosSale.NetTotal), nameof(PosSale.TaxTotal), nameof(PosSale.CartDiscount), nameof(PosSale.Total),
                         nameof(PosSale.Tip), nameof(PosSale.Paid), nameof(PosSale.Change), nameof(PosSale.CostTotal) })
            {
                e.Property(p).HasPrecision(19, 4);
            }

            e.HasIndex(x => x.ClientOrderId).IsUnique();
            e.HasIndex(x => x.Number);
            e.HasIndex(x => new { x.TillId, x.BusinessDate });
            e.HasIndex(x => new { x.BranchId, x.BusinessDate });
            e.HasIndex(x => x.CustomerId);
            e.HasIndex(x => x.OriginalSaleId);
            e.HasOne<Till>().WithMany().HasForeignKey(x => x.TillId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PosSaleLine>(e =>
        {
            e.ToTable("pos_sale_line");
            e.Property(x => x.Code).HasMaxLength(40).IsRequired();
            e.Property(x => x.Description).HasMaxLength(300).IsRequired();
            e.Property(x => x.OptionsJson).HasColumnType("text");
            e.Property(x => x.Qty).HasPrecision(19, 6);
            e.Property(x => x.ReturnedQty).HasPrecision(19, 6);
            foreach (var p in new[] { nameof(PosSaleLine.UnitPrice), nameof(PosSaleLine.Discount), nameof(PosSaleLine.NetAmount), nameof(PosSaleLine.TaxAmount),
                         nameof(PosSaleLine.Total), nameof(PosSaleLine.CostAmount) })
            {
                e.Property(p).HasPrecision(19, 4);
            }

            e.HasIndex(x => x.SaleId);
            e.HasIndex(x => x.ProductId);
            e.HasOne<PosSale>().WithMany().HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PosSaleTax>(e =>
        {
            e.ToTable("pos_sale_tax");
            e.Property(x => x.Code).HasMaxLength(20).IsRequired();
            e.Property(x => x.RatePercent).HasPrecision(9, 4);
            e.Property(x => x.BaseAmount).HasPrecision(19, 4);
            e.Property(x => x.TaxAmount).HasPrecision(19, 4);
            e.HasIndex(x => x.SaleId);
            e.HasOne<PosSale>().WithMany().HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PosPayment>(e =>
        {
            e.ToTable("pos_payment");
            e.Property(x => x.Kind).HasConversion<int>();
            e.Property(x => x.Amount).HasPrecision(19, 4);
            e.Property(x => x.Reference).HasMaxLength(60);
            e.HasIndex(x => x.SaleId);
            e.HasOne<PosSale>().WithMany().HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PaymentMethod>().WithMany().HasForeignKey(x => x.PaymentMethodId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
