using System.Text.Json;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data.Platform;
using Microsoft.EntityFrameworkCore;
using static ErpPos.Platform.Data.Platform.CloudImportContext;

namespace ErpPos.Inventory.Infrastructure;

// ERP SaaS master data → Inventory tables (POS-LAN-PLAN §6). A local record that already has the same
// natural key (unit symbol, category name, product code…) and no cloud link is adopted, not duplicated.

internal static class CloudInventory
{
    /// <summary>The product's unit, or the "un" unit (created if missing).</summary>
    public static async Task<Guid> UnitOrDefaultAsync(CloudImportContext context, long? cloudUnitId, CancellationToken ct)
    {
        if (await context.LocalIdAsync("units", cloudUnitId, ct).ConfigureAwait(false) is { } id)
        {
            return id;
        }

        var un = await context.Db.Set<Unit>().FirstOrDefaultAsync(u => u.Symbol == "un", ct).ConfigureAwait(false)
            ?? context.Db.ChangeTracker.Entries<Unit>().Select(e => e.Entity).FirstOrDefault(u => u.Symbol == "un");
        if (un is null)
        {
            un = new Unit("Unidade", "un", UnitKind.Count, 0);
            context.Db.Add(un);
        }

        return un.Id;
    }

    public static ProductionZone Zone(string? printZone) => printZone?.ToLowerInvariant() switch
    {
        "kitchen" or "both" => ProductionZone.Kitchen,
        "bar" => ProductionZone.Bar,
        _ => ProductionZone.None,
    };

    public static async Task<Product?> ProductAsync(CloudImportContext context, long? cloudId, CancellationToken ct) =>
        await context.LocalIdAsync("products", cloudId, ct).ConfigureAwait(false) is { } id
            ? await context.Db.Set<Product>().FirstOrDefaultAsync(p => p.Id == id, ct).ConfigureAwait(false)
            : null;
}

internal sealed class WarehouseCloudImporter : ICloudImporter
{
    public string Entity => "warehouses";

    public int Order => 20;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            var name = Text(row, "name") ?? $"Warehouse {cloudId}";
            var branchId = await context.LocalIdAsync("branches", Number(row, "branch_id"), ct).ConfigureAwait(false);
            var warehouse = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false) is { } id
                ? await context.Db.Set<Warehouse>().FirstOrDefaultAsync(w => w.Id == id, ct).ConfigureAwait(false)
                : null;
            if (warehouse is null
                && await context.UnclaimedAsync(Entity, context.Db.Set<Warehouse>().Where(w => w.BranchId == branchId || w.BranchId == null), w => w.Name, name, ct).ConfigureAwait(false) is { } setup)
            {
                warehouse = setup; // the warehouse made at setup becomes this one, so the till keeps selling from it
                await context.MapAsync(Entity, cloudId, warehouse.Id, ct).ConfigureAwait(false);
            }

            if (warehouse is null)
            {
                var code = $"W{cloudId}";
                for (var i = 2; await context.Db.Set<Warehouse>().AnyAsync(w => w.Code == code, ct).ConfigureAwait(false); i++)
                {
                    code = $"W{cloudId}-{i}";
                }

                warehouse = new Warehouse(code, name, branchId, WarehouseKind.Store) { AllowSales = true };
                context.Db.Add(warehouse);
                await context.MapAsync(Entity, cloudId, warehouse.Id, ct).ConfigureAwait(false);
            }

            warehouse.Rename(name);
            warehouse.BranchId = branchId;
            warehouse.Address = Text(row, "address");
            warehouse.IsActive = true;
            warehouse.IsDeleted = false;
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct)
    {
        foreach (var w in await context.Db.Set<Warehouse>().Where(w => localIds.Contains(w.Id)).ToListAsync(ct).ConfigureAwait(false))
        {
            w.IsActive = false;
        }
    }
}

internal sealed class UnitCloudImporter : ICloudImporter
{
    public string Entity => "units";

    public int Order => 21;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            var name = Text(row, "name") ?? $"Unit {cloudId}";
            var unit = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false) is { } id
                ? await context.Db.Set<Unit>().FirstOrDefaultAsync(u => u.Id == id, ct).ConfigureAwait(false)
                : null;
            if (unit is null)
            {
                var mapped = await context.Db.Set<CloudMapEntry>().Where(m => m.Entity == Entity).Select(m => m.LocalId).ToListAsync(ct).ConfigureAwait(false);
                unit = await context.Db.Set<Unit>().FirstOrDefaultAsync(u => (u.Symbol == name || u.Name == name) && !mapped.Contains(u.Id), ct).ConfigureAwait(false);
                if (unit is null)
                {
                    var symbol = name.Length > 10 ? name[..10] : name;
                    for (var i = 2; await context.Db.Set<Unit>().AnyAsync(u => u.Symbol == symbol, ct).ConfigureAwait(false); i++)
                    {
                        symbol = $"{(name.Length > 7 ? name[..7] : name)}-{i}";
                    }

                    unit = new Unit(name, symbol, UnitKind.Count, 2);
                    context.Db.Add(unit);
                }

                await context.MapAsync(Entity, cloudId, unit.Id, ct).ConfigureAwait(false);
            }

            unit.IsActive = true;
            unit.IsDeleted = false;
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct)
    {
        foreach (var u in await context.Db.Set<Unit>().Where(u => localIds.Contains(u.Id)).ToListAsync(ct).ConfigureAwait(false))
        {
            u.IsActive = false;
        }
    }
}

internal sealed class CategoryCloudImporter : ICloudImporter
{
    public string Entity => "categories";

    public int Order => 22;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        // Parents first, so a child finds its parent's local id.
        foreach (var row in rows.OrderBy(r => Number(r, "parent_id") is > 0 ? 1 : 0))
        {
            var cloudId = Number(row, "id")!.Value;
            var isProductCategory = string.Equals(Text(row, "type"), "product & service", StringComparison.OrdinalIgnoreCase);
            var category = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false) is { } id
                ? await context.Db.Set<Category>().FirstOrDefaultAsync(c => c.Id == id, ct).ConfigureAwait(false)
                : null;
            if (!isProductCategory)
            {
                // Income / expense categories are for accounting, not the POS.
                if (category is not null)
                {
                    category.IsActive = false;
                }

                continue;
            }

            var parentId = await context.LocalIdAsync(Entity, Number(row, "parent_id"), ct).ConfigureAwait(false);
            var name = Text(row, "name") ?? $"Category {cloudId}";
            if (category is null)
            {
                var mapped = await context.Db.Set<CloudMapEntry>().Where(m => m.Entity == Entity).Select(m => m.LocalId).ToListAsync(ct).ConfigureAwait(false);
                category = await context.Db.Set<Category>().FirstOrDefaultAsync(c => c.Name == name && c.ParentId == parentId && !mapped.Contains(c.Id), ct).ConfigureAwait(false);
                if (category is null)
                {
                    category = new Category(await FreeNameAsync(context, name, parentId, null, ct).ConfigureAwait(false), parentId);
                    context.Db.Add(category);
                }

                await context.MapAsync(Entity, cloudId, category.Id, ct).ConfigureAwait(false);
            }
            else if (category.Name != name || category.ParentId != parentId)
            {
                category.ParentId = parentId;
                category.Rename(await FreeNameAsync(context, name, parentId, category.Id, ct).ConfigureAwait(false));
            }

            category.ShowOnPos = Flag(row, "show_on_pos", true);
            category.ProductionZone = CloudInventory.Zone(Text(row, "print_zone"));
            category.IsActive = true;
            category.IsDeleted = false;
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct)
    {
        foreach (var c in await context.Db.Set<Category>().Where(c => localIds.Contains(c.Id)).ToListAsync(ct).ConfigureAwait(false))
        {
            c.IsActive = false;
        }
    }

    private static async Task<string> FreeNameAsync(CloudImportContext context, string name, Guid? parentId, Guid? self, CancellationToken ct)
    {
        var candidate = name;
        for (var i = 2; await context.Db.Set<Category>().AnyAsync(c => c.Name == candidate && c.ParentId == parentId && c.Id != self, ct).ConfigureAwait(false); i++)
        {
            candidate = $"{name} ({i})";
        }

        return candidate;
    }
}

internal sealed class ProductCloudImporter : ICloudImporter
{
    public string Entity => "products";

    public int Order => 30;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            var product = await CloudInventory.ProductAsync(context, cloudId, ct).ConfigureAwait(false);
            if (IsTombstone(row))
            {
                if (product is not null)
                {
                    (product.IsActive, product.ShowOnPos) = (false, false);
                }

                continue;
            }

            var name = Text(row, "name") ?? $"Product {cloudId}";
            var sku = Text(row, "sku");
            var type = Text(row, "type")?.ToLowerInvariant();
            var unitId = await CloudInventory.UnitOrDefaultAsync(context, Number(row, "unit_id"), ct).ConfigureAwait(false);
            if (product is null)
            {
                var mapped = await context.Db.Set<CloudMapEntry>().Where(m => m.Entity == Entity).Select(m => m.LocalId).ToListAsync(ct).ConfigureAwait(false);
                product = sku is null ? null
                    : await context.Db.Set<Product>().FirstOrDefaultAsync(p => p.Code == sku && !mapped.Contains(p.Id), ct).ConfigureAwait(false);
                if (product is null)
                {
                    var code = sku ?? $"P{cloudId}";
                    for (var i = 2; await context.Db.Set<Product>().AnyAsync(p => p.Code == code, ct).ConfigureAwait(false); i++)
                    {
                        code = $"{sku ?? "P" + cloudId}-{i}";
                    }

                    product = new Product(ProductKind.StockItem, code, name, unitId);
                    context.Db.Add(product);
                }

                await context.MapAsync(Entity, cloudId, product.Id, ct).ConfigureAwait(false);
            }

            product.Rename(name);
            // Kit / dish come from the kit items and recipes; here only service / ingredient / product.
            product.Kind = type switch
            {
                "service" => ProductKind.Service,
                "ingredient" => ProductKind.Ingredient,
                _ => product.Kind is ProductKind.Kit or ProductKind.Composite ? product.Kind : ProductKind.StockItem,
            };
            product.BaseUnitId = unitId;
            product.CategoryId = await context.LocalIdAsync("categories", Number(row, "category_id"), ct).ConfigureAwait(false);
            product.SalePrice = Amount(row, "sale_price");
            product.CostPrice = Amount(row, "purchase_price");
            product.PriceIncludesTax = !string.Equals(Text(row, "sale_price_type"), "exclusive", StringComparison.OrdinalIgnoreCase);
            product.ShowOnPos = Flag(row, "show_on_pos", true) && type != "ingredient";
            product.TrackStock = Product.HasOwnStock(product.Kind) && Flag(row, "affect_stock", true);
            product.AllowNegative = Flag(row, "allow_negative_stock");
            product.ProductionZone = CloudInventory.Zone(Text(row, "print_zone"));
            product.PrepMinutes = Number(row, "preparation_time") is > 0 and var prep ? (int)prep : null;
            product.Description = Text(row, "description");
            product.IsActive = true;
            product.IsDeleted = false;

            await SyncTaxAsync(context, product.Id, Number(row, "tax_id"), ct).ConfigureAwait(false);
            if (sku is not null && !await context.Db.Set<Barcode>().AnyAsync(b => b.Value == sku, ct).ConfigureAwait(false)
                && !context.Db.ChangeTracker.Entries<Barcode>().Any(e => e.Entity.Value == sku))
            {
                context.Db.Add(new Barcode(product.Id, sku, unitId, 1));
            }
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct)
    {
        foreach (var p in await context.Db.Set<Product>().Where(p => localIds.Contains(p.Id)).ToListAsync(ct).ConfigureAwait(false))
        {
            (p.IsActive, p.ShowOnPos) = (false, false);
        }
    }

    private static async Task SyncTaxAsync(CloudImportContext context, Guid productId, long? cloudTaxId, CancellationToken ct)
    {
        var taxId = await context.LocalIdAsync("taxes", cloudTaxId, ct).ConfigureAwait(false);
        var current = await context.Db.Set<ProductTax>().Where(t => t.ProductId == productId).ToListAsync(ct).ConfigureAwait(false);
        context.Db.RemoveRange(current.Where(t => t.TaxCodeId != taxId));
        if (taxId is { } id && current.All(t => t.TaxCodeId != id))
        {
            context.Db.Add(new ProductTax(productId, id));
        }
    }
}

internal sealed class VariantCloudImporter : ICloudImporter
{
    public string Entity => "product_variants";

    public int Order => 31;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            var product = await CloudInventory.ProductAsync(context, Number(row, "product_service_id"), ct).ConfigureAwait(false);
            if (product is null)
            {
                continue; // the product comes first; the next pull links it
            }

            var label = string.Join(" / ", new[] { Text(row, "size"), Text(row, "color") }.Where(s => s is not null));
            var variant = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false) is { } id
                ? await context.Db.Set<Variant>().FirstOrDefaultAsync(v => v.Id == id, ct).ConfigureAwait(false)
                : null;
            if (variant is null)
            {
                var code = Text(row, "sku") ?? $"{product.Code}-V{cloudId}";
                for (var i = 2; await context.Db.Set<Variant>().AnyAsync(v => v.Code == code, ct).ConfigureAwait(false); i++)
                {
                    code = $"{product.Code}-V{cloudId}-{i}";
                }

                variant = new Variant(product.Id, code, label.Length > 0 ? label : code);
                context.Db.Add(variant);
                await context.MapAsync(Entity, cloudId, variant.Id, ct).ConfigureAwait(false);
            }

            variant.Label = label.Length > 0 ? label : variant.Code;
            variant.SalePrice = Amount(row, "sale_price") is > 0 and var price ? price : null;
            variant.CostPrice = Amount(row, "purchase_price") is > 0 and var cost ? cost : null;
            variant.Sort = (int)(Number(row, "sort_order") ?? 0);
            variant.IsActive = true;
            variant.IsDeleted = false;
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct)
    {
        foreach (var v in await context.Db.Set<Variant>().Where(v => localIds.Contains(v.Id)).ToListAsync(ct).ConfigureAwait(false))
        {
            v.IsActive = false;
        }
    }
}

/// <summary>ERP SaaS option items (grouped by option_group name) → option groups and choices.</summary>
internal sealed class OptionCloudImporter : ICloudImporter
{
    public string Entity => "product_option_items";

    public int Order => 32;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            var parent = await CloudInventory.ProductAsync(context, Number(row, "parent_product_id"), ct).ConfigureAwait(false);
            var option = await CloudInventory.ProductAsync(context, Number(row, "option_product_id"), ct).ConfigureAwait(false);
            if (parent is null || option is null)
            {
                continue;
            }

            var groupName = Text(row, "option_group") ?? "Options";
            var group = await context.Db.Set<OptionGroup>().FirstOrDefaultAsync(g => g.ProductId == parent.Id && g.Name == groupName, ct).ConfigureAwait(false)
                ?? context.Db.ChangeTracker.Entries<OptionGroup>().Select(e => e.Entity).FirstOrDefault(g => g.ProductId == parent.Id && g.Name == groupName);
            if (group is null)
            {
                group = new OptionGroup(parent.Id, groupName) { MaxChoices = 0 };
                context.Db.Add(group);
            }

            var required = Flag(row, "is_required");
            group.Required = group.Required || required;
            group.MinChoices = group.Required ? Math.Max(group.MinChoices, 1) : group.MinChoices;

            var choice = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false) is { } id
                ? await context.Db.Set<OptionChoice>().FirstOrDefaultAsync(c => c.Id == id, ct).ConfigureAwait(false)
                : null;
            var qty = Amount(row, "quantity", 1);
            if (choice is null || choice.GroupId != group.Id)
            {
                if (choice is not null)
                {
                    context.Db.Remove(choice);
                }

                choice = new OptionChoice(group.Id, option.Id, qty <= 0 ? 1 : qty, option.BaseUnitId);
                context.Db.Add(choice);
                await context.MapAsync(Entity, cloudId, choice.Id, ct).ConfigureAwait(false);
            }

            choice.OptionProductId = option.Id;
            choice.Qty = qty <= 0 ? 1 : qty;
            choice.UnitId = option.BaseUnitId;
            choice.Sort = (int)(Number(row, "sort_order") ?? 0);
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct) =>
        context.Db.RemoveRange(await context.Db.Set<OptionChoice>().Where(c => localIds.Contains(c.Id)).ToListAsync(ct).ConfigureAwait(false));
}

internal sealed class KitCloudImporter : ICloudImporter
{
    public string Entity => "product_kit_items";

    public int Order => 33;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            var kit = await CloudInventory.ProductAsync(context, Number(row, "kit_product_id"), ct).ConfigureAwait(false);
            var component = await CloudInventory.ProductAsync(context, Number(row, "component_product_id"), ct).ConfigureAwait(false);
            if (kit is null || component is null)
            {
                continue;
            }

            kit.Kind = ProductKind.Kit;
            kit.TrackStock = false;
            var line = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false) is { } id
                ? await context.Db.Set<KitComponent>().FirstOrDefaultAsync(k => k.Id == id, ct).ConfigureAwait(false)
                : null;
            var qty = Amount(row, "quantity", 1);
            if (line is null || line.KitProductId != kit.Id)
            {
                if (line is not null)
                {
                    context.Db.Remove(line);
                }

                line = new KitComponent(kit.Id, component.Id, qty, component.BaseUnitId);
                context.Db.Add(line);
                await context.MapAsync(Entity, cloudId, line.Id, ct).ConfigureAwait(false);
            }

            (line.ComponentProductId, line.Qty, line.UnitId) = (component.Id, qty, component.BaseUnitId);
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct) =>
        context.Db.RemoveRange(await context.Db.Set<KitComponent>().Where(k => localIds.Contains(k.Id)).ToListAsync(ct).ConfigureAwait(false));
}

/// <summary>
/// ERP SaaS recipe rows (one per ingredient) → one approved local recipe per dish and version, its
/// lines replaced by what ERP SaaS has. Loss % is added to the quantity (what the kitchen really uses).
/// </summary>
internal sealed class RecipeCloudImporter : ICloudImporter
{
    public string Entity => "product_recipes";

    public int Order => 34;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            var dish = await CloudInventory.ProductAsync(context, Number(row, "product_id"), ct).ConfigureAwait(false);
            var ingredient = await CloudInventory.ProductAsync(context, Number(row, "ingredient_product_id"), ct).ConfigureAwait(false);
            if (dish is null || ingredient is null)
            {
                continue;
            }

            dish.Kind = ProductKind.Composite;
            dish.TrackStock = false;
            var version = (int)Math.Max(1, Number(row, "version") ?? 1);
            var recipe = await context.Db.Set<Recipe>().FirstOrDefaultAsync(r => r.ProductId == dish.Id && r.VariantId == Guid.Empty && r.RecipeVersion == version, ct).ConfigureAwait(false)
                ?? context.Db.ChangeTracker.Entries<Recipe>().Select(e => e.Entity).FirstOrDefault(r => r.ProductId == dish.Id && r.VariantId == Guid.Empty && r.RecipeVersion == version);
            if (recipe is null)
            {
                recipe = new Recipe(dish.Id, Guid.Empty, version, 1, dish.BaseUnitId) { Status = RecipeStatus.Approved, ApprovedAtUtc = DateTime.UtcNow };
                context.Db.Add(recipe);
            }

            var qty = Amount(row, "quantity") * (1 + (Amount(row, "loss_percent") / 100m));
            var unitId = await context.LocalIdAsync("units", Number(row, "unit_id"), ct).ConfigureAwait(false) ?? ingredient.BaseUnitId;
            var line = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false) is { } id
                ? await context.Db.Set<RecipeLine>().FirstOrDefaultAsync(l => l.Id == id, ct).ConfigureAwait(false)
                : null;
            if (line is null || line.RecipeId != recipe.Id)
            {
                if (line is not null)
                {
                    context.Db.Remove(line);
                }

                line = new RecipeLine(recipe.Id, ingredient.Id, qty, unitId);
                context.Db.Add(line);
                await context.MapAsync(Entity, cloudId, line.Id, ct).ConfigureAwait(false);
            }

            (line.IngredientProductId, line.Qty, line.UnitId) = (ingredient.Id, qty, unitId);
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct) =>
        context.Db.RemoveRange(await context.Db.Set<RecipeLine>().Where(l => localIds.Contains(l.Id)).ToListAsync(ct).ConfigureAwait(false));
}

/// <summary>
/// Brings local stock in line with ERP SaaS: target = cloud quantity + what was moved here and not
/// yet uploaded. The difference is posted as an adjustment (source "cloud.stock"), so the ledger
/// stays the single source of truth. Lot / serial tracked products are left to the stock documents.
/// </summary>
internal sealed class CloudStockImporter(StockService stock) : ICloudStockImporter
{
    public const string SourceType = "cloud.stock";

    public async Task<int> ApplyAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, DateTime sinceUtc, IReadOnlySet<Guid> syncedSources, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(syncedSources);
        var synced = syncedSources.ToList(); // already in ERP SaaS's figure: not added again
        var lines = new List<StockLine>();
        foreach (var row in rows)
        {
            var warehouseId = await context.LocalIdAsync("warehouses", Number(row, "warehouse_id"), ct).ConfigureAwait(false);
            var product = await CloudInventory.ProductAsync(context, Number(row, "product_id"), ct).ConfigureAwait(false);
            if (warehouseId is not { } wh || product is not { TrackStock: true, Tracking: StockTracking.None })
            {
                continue;
            }

            var variantId = await context.LocalIdAsync("product_variants", Number(row, "product_variant_id"), ct).ConfigureAwait(false) ?? Guid.Empty;
            var unsynced = await context.Db.Set<StockMovement>()
                .Where(m => m.WarehouseId == wh && m.ProductId == product.Id && m.VariantId == variantId && m.SourceType != SourceType && m.PostedAtUtc >= sinceUtc && !synced.Contains(m.SourceId))
                .SumAsync(m => (decimal?)m.Qty, ct).ConfigureAwait(false) ?? 0;
            var onHand = await context.Db.Set<StockBalance>()
                .Where(b => b.WarehouseId == wh && b.ProductId == product.Id && b.VariantId == variantId)
                .SumAsync(b => (decimal?)b.QtyOnHand, ct).ConfigureAwait(false) ?? 0;
            var delta = Amount(row, "quantity") + unsynced - onHand;
            if (delta != 0)
            {
                lines.Add(new StockLine(wh, product.Id, delta, VariantId: variantId));
            }
        }

        if (lines.Count == 0)
        {
            return 0;
        }

        var posted = 0;
        foreach (var direction in new[] { MovementType.AdjustmentIn, MovementType.AdjustmentOut })
        {
            var batch = lines.Where(l => direction == MovementType.AdjustmentIn ? l.Qty > 0 : l.Qty < 0).ToList();
            if (batch.Count == 0)
            {
                continue;
            }

            // ERP SaaS is the truth for its quantity: a cloud figure below zero is taken as it is.
            var result = await stock.PostAsync(new StockPosting(direction, SourceType, Guid.NewGuid(), DateOnly.FromDateTime(DateTime.Now), batch,
                NegativeApprovalId: Guid.Empty, Note: "ERP SaaS stock"), ct).ConfigureAwait(false);
            if (result.Success)
            {
                posted += batch.Count;
            }
        }

        return posted;
    }
}

/// <summary>
/// ERP SaaS kitchen_daily_specials → plate of the day. The special's own product comes with the products
/// (hidden from the menu); the POS shows it on its date only.
/// </summary>
internal sealed class DailySpecialCloudImporter : ICloudImporter
{
    public string Entity => "daily_specials";

    public int Order => 35;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            if (await context.LocalIdAsync("products", Number(row, "product_id"), ct).ConfigureAwait(false) is not { } productId
                || Text(row, "special_date") is not { Length: >= 10 } day
                || !DateOnly.TryParseExact(day[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
            {
                continue; // the product comes first; the next pull links it
            }

            var source = await context.LocalIdAsync("products", Number(row, "source_product_id"), ct).ConfigureAwait(false);
            var special = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false) is { } id
                ? await context.Db.Set<DailySpecial>().FirstOrDefaultAsync(s => s.Id == id, ct).ConfigureAwait(false)
                : null;
            if (special is not null && (special.ProductId != productId || special.Date != date))
            {
                context.Db.Remove(special); // moved to another dish or day in ERP SaaS
                special = null;
            }

            if (special is null)
            {
                special = new DailySpecial(date, productId, source,
                    Flag(row, "is_on_the_spot") || source is null ? DailySpecialKind.OnTheSpot : DailySpecialKind.FromDish, 0, 0);
                context.Db.Add(special);
                await context.MapAsync(Entity, cloudId, special.Id, ct).ConfigureAwait(false);
            }

            special.Price = Amount(row, "selling_price");
            special.PlannedQty = Amount(row, "quantity_planned");
            special.Note = Text(row, "notes");
            special.Status = Text(row, "status") == "cancelled" ? DailySpecialStatus.Cancelled : DailySpecialStatus.Active;

            // Sold through the special only, never from the menu.
            if (await context.Db.Set<Product>().FirstOrDefaultAsync(p => p.Id == productId, ct).ConfigureAwait(false) is { } product)
            {
                product.ShowOnPos = false;
            }
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct)
    {
        foreach (var s in await context.Db.Set<DailySpecial>().Where(s => localIds.Contains(s.Id)).ToListAsync(ct).ConfigureAwait(false))
        {
            s.Status = DailySpecialStatus.Cancelled;
        }
    }
}
