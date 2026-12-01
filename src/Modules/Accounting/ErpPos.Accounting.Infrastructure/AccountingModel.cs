using ErpPos.Accounting.Domain;
using ErpPos.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Accounting.Infrastructure;

/// <summary>Running numbers of the ledger (one row per counter, taken atomically).</summary>
public sealed class LedgerCounter
{
    public string Name { get; set; } = string.Empty;

    public long Value { get; set; }
}

/// <summary>Accounting tables, prefix <c>acc_</c>: chart, names, journals and lines, account mapping.</summary>
public sealed class AccountingModel : IModuleModel
{
    public string TablePrefix => "acc";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LedgerAccount>(e =>
        {
            e.ToTable("acc_account");
            e.Property(x => x.Code).HasMaxLength(20).IsRequired();
            e.Property(x => x.Name).HasMaxLength(150).IsRequired();
            e.Property(x => x.Class).HasConversion<int>();
            e.Ignore(x => x.DebitNormal);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.ParentId);
        });

        modelBuilder.Entity<AccountName>(e =>
        {
            e.ToTable("acc_account_name");
            e.Property(x => x.Language).HasMaxLength(5).IsRequired();
            e.Property(x => x.Name).HasMaxLength(150).IsRequired();
            e.HasIndex(x => new { x.AccountId, x.Language }).IsUnique();
            e.HasOne<LedgerAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Journal>(e =>
        {
            e.ToTable("acc_journal");
            e.Property(x => x.Kind).HasConversion<int>();
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.Description).HasMaxLength(300).IsRequired();
            e.Property(x => x.SourceType).HasMaxLength(30).IsRequired();
            e.Property(x => x.Reference).HasMaxLength(60);
            e.Ignore(x => x.Number);
            e.HasIndex(x => x.Seq).IsUnique();
            e.HasIndex(x => x.Date);
            e.HasIndex(x => new { x.SourceType, x.SourceId });
        });

        modelBuilder.Entity<JournalLine>(e =>
        {
            e.ToTable("acc_journal_line");
            e.Property(x => x.PartyType).HasConversion<int?>();
            e.Property(x => x.Description).HasMaxLength(200);
            e.HasIndex(x => x.JournalId);
            e.HasIndex(x => new { x.AccountId, x.Date });
            e.HasIndex(x => new { x.PartyType, x.PartyId });
            e.HasIndex(x => x.SourceLineId);
            e.HasOne<Journal>().WithMany().HasForeignKey(x => x.JournalId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<LedgerAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AccountMapping>(e =>
        {
            e.ToTable("acc_mapping");
            e.Property(x => x.Key).HasMaxLength(50).IsRequired();
            e.Property(x => x.ScopeType).HasMaxLength(30);
            e.HasIndex(x => new { x.Key, x.ScopeType, x.ScopeId }).IsUnique();
            e.HasOne<LedgerAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FiscalYear>(e =>
        {
            e.ToTable("acc_fiscal_year");
            e.Property(x => x.Name).HasMaxLength(40).IsRequired();
            e.Property(x => x.Status).HasConversion<int>();
            e.HasIndex(x => x.StartDate).IsUnique();
        });

        modelBuilder.Entity<FiscalPeriod>(e =>
        {
            e.ToTable("acc_period");
            e.Property(x => x.Status).HasConversion<int>();
            e.HasIndex(x => new { x.FiscalYearId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.StartDate, x.EndDate });
            e.HasOne<FiscalYear>().WithMany().HasForeignKey(x => x.FiscalYearId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BankStatement>(e =>
        {
            e.ToTable("acc_bank_statement");
            e.Property(x => x.FileName).HasMaxLength(200);
            e.HasIndex(x => new { x.AccountId, x.ToDate });
        });

        modelBuilder.Entity<BankStatementLine>(e =>
        {
            e.ToTable("acc_bank_statement_line");
            e.Property(x => x.Description).HasMaxLength(200).IsRequired();
            e.Property(x => x.Reference).HasMaxLength(100);
            e.HasIndex(x => x.StatementId);
            e.HasIndex(x => x.MatchedJournalLineId);
            e.HasOne<BankStatement>().WithMany().HasForeignKey(x => x.StatementId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RecurringJournal>(e =>
        {
            e.ToTable("acc_recurring");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Description).HasMaxLength(300).IsRequired();
            e.Property(x => x.Reference).HasMaxLength(60);
            e.Property(x => x.Frequency).HasConversion<int>();
            e.HasIndex(x => new { x.IsActive, x.NextDate });
        });

        modelBuilder.Entity<RecurringJournalLine>(e =>
        {
            e.ToTable("acc_recurring_line");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Description).HasMaxLength(200);
            e.HasIndex(x => x.RecurringJournalId);
        });

        modelBuilder.Entity<BudgetLine>(e =>
        {
            e.ToTable("acc_budget");
            e.HasIndex(x => new { x.Year, x.AccountId, x.BranchId, x.Month });
        });

        // ---- cost centres ----
        modelBuilder.Entity<CostCentre>(e =>
        {
            e.ToTable("acc_cost_centre");
            e.Property(x => x.Code).HasMaxLength(20);
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<CostCentreBudget>(e =>
        {
            e.ToTable("acc_cc_budget");
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasIndex(x => new { x.CostCentreId, x.Year }).IsUnique();
        });

        modelBuilder.Entity<CostCentreBudgetLine>(e =>
        {
            e.ToTable("acc_cc_budget_line");
            e.HasQueryFilter(x => !x.IsDeleted); // replaced when the budget is saved
            e.Property(x => x.Amount).HasPrecision(19, 4);
            e.HasIndex(x => x.BudgetId);
        });

        modelBuilder.Entity<AllocationTemplate>(e =>
        {
            e.ToTable("acc_allocation_template");
            e.Property(x => x.Name).HasMaxLength(100);
        });

        modelBuilder.Entity<AllocationTemplateLine>(e =>
        {
            e.ToTable("acc_allocation_line");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.Percent).HasPrecision(9, 4);
            e.HasIndex(x => x.TemplateId);
        });

        modelBuilder.Entity<AllocationRun>(e =>
        {
            e.ToTable("acc_allocation_run");
            e.Property(x => x.Amount).HasPrecision(19, 4);
            e.HasIndex(x => new { x.TemplateId, x.Period }).IsUnique();
        });

        // ---- fixed assets ----
        modelBuilder.Entity<AssetCategory>(e =>
        {
            e.ToTable("acc_asset_category");
            e.Property(x => x.Code).HasMaxLength(20);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.ResidualPct).HasPrecision(9, 4);
            e.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<AssetLocation>(e =>
        {
            e.ToTable("acc_asset_location");
            e.Property(x => x.Name).HasMaxLength(100);
        });

        modelBuilder.Entity<FixedAsset>(e =>
        {
            e.ToTable("acc_asset");
            e.Property(x => x.Number).HasMaxLength(30);
            e.Property(x => x.Name).HasMaxLength(150);
            e.Property(x => x.SerialNo).HasMaxLength(60);
            e.Property(x => x.Note).HasMaxLength(1000);
            e.Property(x => x.Cost).HasPrecision(19, 4);
            e.Property(x => x.ResidualValue).HasPrecision(19, 4);
            e.Property(x => x.Accumulated).HasPrecision(19, 4);
            e.Property(x => x.DisposalAmount).HasPrecision(19, 4);
            e.Ignore(x => x.BookValue);
            e.Ignore(x => x.MonthlyDepreciation);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => new { x.Status, x.CategoryId });
        });

        modelBuilder.Entity<AssetDepreciation>(e =>
        {
            e.ToTable("acc_asset_depreciation");
            e.Property(x => x.Amount).HasPrecision(19, 4);
            e.HasIndex(x => new { x.AssetId, x.Period }).IsUnique();
            e.HasIndex(x => x.RunId);
        });

        modelBuilder.Entity<DepreciationRun>(e =>
        {
            e.ToTable("acc_depreciation_run");
            e.Property(x => x.Total).HasPrecision(19, 4);
            e.HasIndex(x => x.Period).IsUnique();
        });

        modelBuilder.Entity<AssetEvent>(e =>
        {
            e.ToTable("acc_asset_event");
            e.Property(x => x.Cost).HasPrecision(19, 4);
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasIndex(x => x.AssetId);
        });

        modelBuilder.Entity<LedgerCounter>(e =>
        {
            e.ToTable("acc_counter");
            e.HasKey(x => x.Name);
            e.Property(x => x.Name).HasMaxLength(30);
        });
    }
}
