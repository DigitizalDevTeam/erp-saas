using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>Inventory tables: prefix <c>inv_</c> (PRODUCTS-INVENTORY §3.3).</summary>
public sealed class InventoryModel : IModuleModel
{
    public string TablePrefix => "inv";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Unit>(e =>
        {
            e.ToTable("inv_unit");
            e.Property(x => x.Name).HasMaxLength(40).IsRequired();
            e.Property(x => x.Symbol).HasMaxLength(10).IsRequired();
            e.Property(x => x.Kind).HasConversion<int>();
            e.HasIndex(x => x.Symbol).IsUnique();
        });

        modelBuilder.Entity<UnitConversion>(e =>
        {
            e.ToTable("inv_unit_conversion");
            e.Property(x => x.Factor).HasPrecision(19, 6);
            e.HasIndex(x => new { x.ProductId, x.FromUnitId, x.ToUnitId }).IsUnique();
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.FromUnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.ToUnitId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Category>(e =>
        {
            e.ToTable("inv_category");
            e.Property(x => x.Name).HasMaxLength(80).IsRequired();
            e.Property(x => x.ProductionZone).HasConversion<int>();
            e.HasIndex(x => new { x.ParentId, x.Name }).IsUnique();
            e.HasOne<Category>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Product>(e =>
        {
            e.ToTable("inv_product");
            e.Property(x => x.Code).HasMaxLength(30).IsRequired();
            e.Property(x => x.Name).HasMaxLength(150).IsRequired();
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.Brand).HasMaxLength(60);
            e.Property(x => x.PosColor).HasMaxLength(9);
            e.Property(x => x.Kind).HasConversion<int>();
            e.Property(x => x.Tracking).HasConversion<int>();
            e.Property(x => x.LotPolicy).HasConversion<int>();
            e.Property(x => x.SerialKind).HasConversion<int>();
            e.Property(x => x.ProductionZone).HasConversion<int>();
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.Name);
            e.HasIndex(x => x.CategoryId);
            e.HasOne<Category>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.BaseUnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.SaleUnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.PurchaseUnitId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductTax>(e =>
        {
            e.ToTable("inv_product_tax");
            e.HasIndex(x => new { x.ProductId, x.TaxCodeId }).IsUnique();
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Barcode>(e =>
        {
            e.ToTable("inv_barcode");
            e.Property(x => x.Value).HasMaxLength(50).IsRequired();
            e.Property(x => x.QtyPerUnit).HasPrecision(19, 6);
            e.HasIndex(x => x.Value).IsUnique();
            e.HasIndex(x => x.ProductId);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Warehouse>(e =>
        {
            e.ToTable("inv_warehouse");
            e.Property(x => x.Code).HasMaxLength(10).IsRequired();
            e.Property(x => x.Name).HasMaxLength(80).IsRequired();
            e.Property(x => x.Address).HasMaxLength(300);
            e.Property(x => x.Kind).HasConversion<int>();
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.BranchId);
        });

        modelBuilder.Entity<Bin>(e =>
        {
            e.ToTable("inv_bin");
            e.Property(x => x.Code).HasMaxLength(20).IsRequired();
            e.Property(x => x.Description).HasMaxLength(120);
            e.HasIndex(x => new { x.WarehouseId, x.Code }).IsUnique();
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StockMovement>(e =>
        {
            e.ToTable("inv_stock_movement");
            e.Property(x => x.Qty).HasPrecision(19, 6);
            e.Property(x => x.UnitCost).HasPrecision(19, 4);
            e.Property(x => x.TotalCost).HasPrecision(19, 4);
            e.Property(x => x.MovementType).HasConversion<int>();
            e.Property(x => x.SourceType).HasMaxLength(40).IsRequired();
            e.Property(x => x.Note).HasMaxLength(200);
            e.Property(x => x.PostedAtUtc).HasPrecision(6);
            e.HasIndex(x => new { x.ProductId, x.WarehouseId, x.BusinessDate });
            e.HasIndex(x => new { x.SourceType, x.SourceId });
            e.HasIndex(x => x.ReversalOfId);
        });

        // One row per key; Guid.Empty means "no variant" / "no lot" so the unique index really holds.
        modelBuilder.Entity<StockBalance>(e =>
        {
            e.ToTable("inv_stock_balance");
            e.Property(x => x.QtyOnHand).HasPrecision(19, 6);
            e.HasIndex(x => new { x.WarehouseId, x.ProductId, x.VariantId, x.LotId }).IsUnique();
            e.HasIndex(x => x.ProductId);
        });

        modelBuilder.Entity<StockCost>(e =>
        {
            e.ToTable("inv_stock_cost");
            e.Property(x => x.QtyOnHand).HasPrecision(19, 6);
            e.Property(x => x.AvgCost).HasPrecision(19, 4);
            e.HasIndex(x => new { x.WarehouseId, x.ProductId, x.VariantId }).IsUnique();
        });

        modelBuilder.Entity<Lot>(e =>
        {
            e.ToTable("inv_lot");
            e.Property(x => x.LotNo).HasMaxLength(40).IsRequired();
            e.HasIndex(x => new { x.ProductId, x.VariantId, x.LotNo }).IsUnique();
        });

        modelBuilder.Entity<SerialUnit>(e =>
        {
            e.ToTable("inv_serial");
            e.Property(x => x.Value).HasMaxLength(60).IsRequired();
            e.Property(x => x.Status).HasConversion<int>();
            e.HasIndex(x => new { x.ProductId, x.Value }).IsUnique();
            e.HasIndex(x => new { x.WarehouseId, x.Status });
        });

        modelBuilder.Entity<StockReceipt>(e =>
        {
            e.ToTable("inv_receipt");
            e.Property(x => x.Number).HasMaxLength(30).IsRequired();
            e.Property(x => x.Kind).HasConversion<int>();
            e.Property(x => x.Note).HasMaxLength(300);
            e.HasIndex(x => x.Number).IsUnique();
        });

        modelBuilder.Entity<StockReceiptLine>(e =>
        {
            e.ToTable("inv_receipt_line");
            e.Property(x => x.Qty).HasPrecision(19, 6);
            e.Property(x => x.BaseQty).HasPrecision(19, 6);
            e.Property(x => x.UnitCost).HasPrecision(19, 4);
            e.Property(x => x.LotNo).HasMaxLength(40);
            e.Property(x => x.Serials).HasColumnType("text");
            e.HasIndex(x => x.ReceiptId);
        });

        modelBuilder.Entity<ProductionOrder>(e =>
        {
            e.ToTable("inv_production_order");
            e.Property(x => x.Number).HasMaxLength(30).IsRequired();
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.PlannedQty).HasPrecision(19, 6);
            e.Property(x => x.ProducedQty).HasPrecision(19, 6);
            e.Property(x => x.LotNo).HasMaxLength(40);
            e.Property(x => x.Note).HasMaxLength(300);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => new { x.Date, x.Status });
            e.HasIndex(x => x.PlanId);
        });

        modelBuilder.Entity<ProductionPlan>(e =>
        {
            e.ToTable("inv_production_plan");
            e.Property(x => x.Note).HasMaxLength(300);
            e.HasIndex(x => new { x.Date, x.WarehouseId });
        });

        modelBuilder.Entity<BuffetEvent>(e =>
        {
            e.ToTable("inv_buffet_event");
            e.Property(x => x.Number).HasMaxLength(30);
            e.Property(x => x.MealService).HasMaxLength(60);
            e.Property(x => x.PricePerCover).HasPrecision(19, 4);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.FoodSafetyNote).HasMaxLength(500);
            e.HasIndex(x => x.Date);
        });

        modelBuilder.Entity<BuffetLine>(e =>
        {
            e.ToTable("inv_buffet_line");
            e.HasQueryFilter(x => !x.IsDeleted); // a draft's lines are replaced when it is saved again
            e.Property(x => x.PerCover).HasPrecision(19, 6);
            e.Property(x => x.PlannedQty).HasPrecision(19, 6);
            e.Property(x => x.UsedQty).HasPrecision(19, 6);
            e.Property(x => x.LeftoverQty).HasPrecision(19, 6);
            e.Property(x => x.WasteQty).HasPrecision(19, 6);
            e.HasIndex(x => x.EventId);
        });

        modelBuilder.Entity<DailySpecial>(e =>
        {
            e.ToTable("inv_daily_special");
            e.Property(x => x.Price).HasPrecision(19, 4);
            e.Property(x => x.PlannedQty).HasPrecision(19, 6);
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasIndex(x => new { x.Date, x.Status });
        });

        modelBuilder.Entity<ProductionPlanLine>(e =>
        {
            e.ToTable("inv_production_plan_line");
            e.HasQueryFilter(x => !x.IsDeleted);
            e.Property(x => x.PerGuest).HasPrecision(19, 6);
            e.Property(x => x.Extra).HasPrecision(19, 6);
            e.HasIndex(x => x.PlanId);
        });

        modelBuilder.Entity<StockAdjustment>(e =>
        {
            e.ToTable("inv_adjustment");
            e.Property(x => x.Number).HasMaxLength(30).IsRequired();
            e.Property(x => x.Kind).HasConversion<int>();
            e.Property(x => x.Reason).HasMaxLength(300).IsRequired();
            e.Property(x => x.Witness).HasMaxLength(120);
            e.HasIndex(x => x.Number).IsUnique();
        });

        modelBuilder.Entity<StockAdjustmentLine>(e =>
        {
            e.ToTable("inv_adjustment_line");
            e.Property(x => x.Qty).HasPrecision(19, 6);
            e.Property(x => x.BaseQty).HasPrecision(19, 6);
            e.Property(x => x.TotalCost).HasPrecision(19, 4);
            e.Property(x => x.LotNo).HasMaxLength(40);
            e.Property(x => x.Serials).HasColumnType("text");
            e.HasIndex(x => x.AdjustmentId);
        });

        modelBuilder.Entity<StockTransfer>(e =>
        {
            e.ToTable("inv_transfer");
            e.Property(x => x.Number).HasMaxLength(30).IsRequired();
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.Note).HasMaxLength(300);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => new { x.ToWarehouseId, x.Status });
        });

        modelBuilder.Entity<StockTransferLine>(e =>
        {
            e.ToTable("inv_transfer_line");
            e.Property(x => x.Qty).HasPrecision(19, 6);
            e.Property(x => x.BaseQty).HasPrecision(19, 6);
            e.Property(x => x.ReceivedQty).HasPrecision(19, 6);
            e.Property(x => x.LotNo).HasMaxLength(40);
            e.Property(x => x.Serials).HasColumnType("text");
            e.HasIndex(x => x.TransferId);
        });

        modelBuilder.Entity<StockCount>(e =>
        {
            e.ToTable("inv_count");
            e.Property(x => x.Number).HasMaxLength(30).IsRequired();
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.Note).HasMaxLength(300);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => new { x.WarehouseId, x.Status });
        });

        modelBuilder.Entity<StockCountLine>(e =>
        {
            e.ToTable("inv_count_line");
            e.Property(x => x.SystemQty).HasPrecision(19, 6);
            e.Property(x => x.CountedQty).HasPrecision(19, 6);
            e.HasIndex(x => x.CountId);
        });

        modelBuilder.Entity<VariantAttributeDef>(e =>
        {
            e.ToTable("inv_attribute");
            e.Property(x => x.Name).HasMaxLength(40).IsRequired();
            e.Property(x => x.Values).HasColumnType("text").IsRequired();
            e.HasIndex(x => x.ProductId);
        });

        modelBuilder.Entity<Variant>(e =>
        {
            e.ToTable("inv_variant");
            e.Property(x => x.Code).HasMaxLength(40).IsRequired();
            e.Property(x => x.Label).HasMaxLength(200).IsRequired();
            e.Property(x => x.SalePrice).HasPrecision(19, 4);
            e.Property(x => x.CostPrice).HasPrecision(19, 4);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.ProductId);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OptionGroup>(e =>
        {
            e.ToTable("inv_option_group");
            e.Property(x => x.Name).HasMaxLength(60).IsRequired();
            e.HasIndex(x => x.ProductId);
        });

        modelBuilder.Entity<OptionChoice>(e =>
        {
            e.ToTable("inv_option_choice");
            e.Property(x => x.Qty).HasPrecision(19, 6);
            e.Property(x => x.Price).HasPrecision(19, 4);
            e.HasIndex(x => x.GroupId);
            e.HasOne<OptionGroup>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.OptionProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<KitComponent>(e =>
        {
            e.ToTable("inv_kit_component");
            e.Property(x => x.Qty).HasPrecision(19, 6);
            e.HasIndex(x => x.KitProductId);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ComponentProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Recipe>(e =>
        {
            e.ToTable("inv_recipe");
            e.Property(x => x.Status).HasConversion<int>();
            e.Property(x => x.YieldQty).HasPrecision(19, 6);
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasIndex(x => new { x.ProductId, x.VariantId, x.RecipeVersion }).IsUnique();
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RecipeLine>(e =>
        {
            e.ToTable("inv_recipe_line");
            e.Property(x => x.Qty).HasPrecision(19, 6);
            e.Property(x => x.LossPct).HasPrecision(9, 4);
            e.HasIndex(x => x.RecipeId);
            e.HasOne<Recipe>().WithMany().HasForeignKey(x => x.RecipeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.IngredientProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RecipeAlternative>(e =>
        {
            e.ToTable("inv_recipe_alternative");
            e.Property(x => x.Qty).HasPrecision(19, 6);
            e.HasIndex(x => x.RecipeLineId);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.AlternativeProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StockRule>(e =>
        {
            e.ToTable("inv_stock_rule");
            e.Property(x => x.MinQty).HasPrecision(19, 6);
            e.Property(x => x.MaxQty).HasPrecision(19, 6);
            e.Property(x => x.ReorderQty).HasPrecision(19, 6);
            e.HasIndex(x => new { x.ProductId, x.VariantId, x.WarehouseId });
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ZoneSource>(e =>
        {
            e.ToTable("inv_branch_zone_source");
            e.Property(x => x.Zone).HasConversion<int>();
            e.HasIndex(x => new { x.BranchId, x.Zone });
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UserWarehouse>(e =>
        {
            e.ToTable("inv_user_warehouse");
            e.HasIndex(x => new { x.UserId, x.WarehouseId }).IsUnique();
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
