using ErpPos.Platform.Data;
using ErpPos.Treasury.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Treasury.Infrastructure;

/// <summary>Treasury tables, prefix <c>trs_</c>: money accounts, movements (the one money path), cash sessions, day closes.</summary>
public sealed class TreasuryModel : IModuleModel
{
    public string TablePrefix => "trs";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MoneyAccount>(e =>
        {
            e.ToTable("trs_account");
            e.Property(x => x.Code).HasMaxLength(20).IsRequired();
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Kind).HasConversion<int>();
            e.Property(x => x.BankName).HasMaxLength(100);
            e.Property(x => x.AccountNumber).HasMaxLength(60);
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.TillId);
        });

        modelBuilder.Entity<MoneyMovement>(e =>
        {
            e.ToTable("trs_movement");
            e.Property(x => x.Direction).HasConversion<int>();
            e.Property(x => x.Kind).HasConversion<int>();
            e.Property(x => x.Amount).HasPrecision(19, 4);
            e.Property(x => x.SourceType).HasMaxLength(30).IsRequired();
            e.Property(x => x.Number).HasMaxLength(30);
            e.Property(x => x.Reference).HasMaxLength(100);
            e.Property(x => x.Counterparty).HasMaxLength(150);
            e.Property(x => x.Category).HasMaxLength(60);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Ignore(x => x.SignedAmount);
            e.HasIndex(x => new { x.AccountId, x.BusinessDate });
            e.HasIndex(x => new { x.SourceType, x.SourceId });
            e.HasIndex(x => x.SessionId);
            e.HasOne<MoneyAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CashSession>(e =>
        {
            e.ToTable("trs_cash_session");
            e.Property(x => x.Number).HasMaxLength(30).IsRequired();
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.OpeningFloat).HasPrecision(19, 4);
            e.Property(x => x.ExpectedCash).HasPrecision(19, 4);
            e.Property(x => x.CountedCash).HasPrecision(19, 4);
            e.Property(x => x.Difference).HasPrecision(19, 4);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.CountDetail).HasMaxLength(300);
            e.HasIndex(x => new { x.TillId, x.Status });
            e.HasIndex(x => new { x.BranchId, x.BusinessDate });
            e.HasOne<MoneyAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DayClose>(e =>
        {
            e.ToTable("trs_day_close");
            e.Property(x => x.ExpectedCash).HasPrecision(19, 4);
            e.Property(x => x.CountedCash).HasPrecision(19, 4);
            e.Property(x => x.Difference).HasPrecision(19, 4);
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasIndex(x => new { x.BranchId, x.BusinessDate });
        });
    }
}
