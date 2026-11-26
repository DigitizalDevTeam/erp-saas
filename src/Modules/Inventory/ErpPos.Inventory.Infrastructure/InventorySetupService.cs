using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>Inventory master data: units, conversions, categories, warehouses, bins, user access.</summary>
public sealed class InventorySetupService(ErpPosDbContext db, IBranchDirectory branches)
{
    // ---- defaults ---------------------------------------------------------------------------

    /// <summary>
    /// Fresh databases get the common units and one store warehouse per branch (plus the in-transit
    /// warehouse transfers use). Existing data is never changed.
    /// </summary>
    public async Task EnsureDefaultsAsync(CancellationToken ct = default)
    {
        if (!await db.Set<Unit>().AnyAsync(ct).ConfigureAwait(false))
        {
            var unit = new Unit("Unit", "un", UnitKind.Count, 0);
            var kg = new Unit("Kilogram", "kg", UnitKind.Weight, 3);
            var g = new Unit("Gram", "g", UnitKind.Weight, 0);
            var litre = new Unit("Litre", "L", UnitKind.Volume, 3);
            var ml = new Unit("Millilitre", "ml", UnitKind.Volume, 0);
            var box = new Unit("Box", "cx", UnitKind.Count, 0);
            db.AddRange(unit, kg, g, litre, ml, box);
            db.Add(new UnitConversion(null, kg.Id, g.Id, 1000m));
            db.Add(new UnitConversion(null, litre.Id, ml.Id, 1000m));
        }

        var withWarehouse = await db.Set<Warehouse>().Where(w => w.BranchId != null).Select(w => w.BranchId!.Value).Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var branch in (await branches.ListActiveAsync(ct).ConfigureAwait(false)).Where(b => !withWarehouse.Contains(b.Id)))
        {
            db.Add(new Warehouse($"{branch.Code}-A", $"Store {branch.Name}", branch.Id, WarehouseKind.Store));
        }

        if (!await db.Set<Warehouse>().AnyAsync(w => w.Kind == WarehouseKind.Transit, ct).ConfigureAwait(false))
        {
            db.Add(new Warehouse("TRANSIT", "In transit", null, WarehouseKind.Transit) { AllowSales = false });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    // ---- units ------------------------------------------------------------------------------

    public async Task<IReadOnlyList<UnitDto>> ListUnitsAsync(CancellationToken ct = default) =>
        await db.Set<Unit>().AsNoTracking().Where(u => !u.IsDeleted).OrderBy(u => u.Kind).ThenBy(u => u.Name)
            .Select(u => new UnitDto(u.Id, u.Name, u.Symbol, (int)u.Kind, u.Decimals, u.IsActive))
            .ToListAsync(ct).ConfigureAwait(false);

    public async Task<InventoryResult> SaveUnitAsync(Guid? id, SaveUnitRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Name) || string.IsNullOrWhiteSpace(r.Symbol) || r.Name.Trim().Length > 40 || r.Symbol.Trim().Length > 10)
        {
            return InventoryResult.Fail("unit.name", "Enter the name (up to 40) and symbol (up to 10).");
        }

        if (r.Decimals is < 0 or > 6 || !Enum.IsDefined(typeof(UnitKind), r.Kind))
        {
            return InventoryResult.Fail("unit.decimals", "Decimals must be between 0 and 6.");
        }

        var symbol = r.Symbol.Trim();
        if (await db.Set<Unit>().AnyAsync(u => u.Symbol == symbol && u.Id != id, ct).ConfigureAwait(false))
        {
            return InventoryResult.Fail("unit.symbol_taken", "Another unit already uses this symbol.");
        }

        Unit unit;
        if (id is null)
        {
            unit = new Unit(r.Name, symbol, (UnitKind)r.Kind, r.Decimals);
            db.Add(unit);
        }
        else
        {
            unit = await db.Set<Unit>().FirstAsync(u => u.Id == id, ct).ConfigureAwait(false);
            unit.Rename(r.Name, symbol);
            unit.Kind = (UnitKind)r.Kind;
            unit.Decimals = r.Decimals;
        }

        unit.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(unit.Id);
    }

    public async Task<IReadOnlyList<UnitConversionDto>> ListConversionsAsync(Guid? productId, CancellationToken ct = default)
    {
        var units = await db.Set<Unit>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Symbol, ct).ConfigureAwait(false);
        var rows = await db.Set<UnitConversion>().AsNoTracking()
            .Where(c => !c.IsDeleted && (productId == null ? c.ProductId == null : c.ProductId == productId || c.ProductId == null))
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(c => new UnitConversionDto(c.Id, c.ProductId, c.FromUnitId, units.GetValueOrDefault(c.FromUnitId) ?? "?",
            c.ToUnitId, units.GetValueOrDefault(c.ToUnitId) ?? "?", c.Factor)).ToList();
    }

    public async Task<InventoryResult> SaveConversionAsync(Guid? id, SaveUnitConversionRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.FromUnitId == r.ToUnitId || r.Factor <= 0)
        {
            return InventoryResult.Fail("conversion.invalid", "Choose two different units and a factor above zero.");
        }

        if (await db.Set<Unit>().CountAsync(u => (u.Id == r.FromUnitId || u.Id == r.ToUnitId) && !u.IsDeleted, ct).ConfigureAwait(false) != 2)
        {
            return InventoryResult.Fail("conversion.unit", "Choose the units.");
        }

        if (await db.Set<UnitConversion>().AnyAsync(c => !c.IsDeleted && c.Id != id && c.ProductId == r.ProductId
                && ((c.FromUnitId == r.FromUnitId && c.ToUnitId == r.ToUnitId) || (c.FromUnitId == r.ToUnitId && c.ToUnitId == r.FromUnitId)), ct).ConfigureAwait(false))
        {
            return InventoryResult.Fail("conversion.exists", "This conversion already exists.");
        }

        UnitConversion row;
        if (id is null)
        {
            row = new UnitConversion(r.ProductId, r.FromUnitId, r.ToUnitId, r.Factor);
            db.Add(row);
        }
        else
        {
            row = await db.Set<UnitConversion>().FirstAsync(c => c.Id == id, ct).ConfigureAwait(false);
            row.Factor = r.Factor;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(row.Id);
    }

    // ---- categories -------------------------------------------------------------------------

    public async Task<IReadOnlyList<CategoryDto>> ListCategoriesAsync(CancellationToken ct = default)
    {
        var all = await db.Set<Category>().AsNoTracking().Where(c => !c.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
        var counts = await db.Set<Product>().Where(p => !p.IsDeleted && p.CategoryId != null)
            .GroupBy(p => p.CategoryId!.Value).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct).ConfigureAwait(false);
        var byId = all.ToDictionary(c => c.Id);
        return all.Select(c => new CategoryDto(c.Id, c.ParentId, c.Name, PathOf(c, byId), c.ShowOnPos, (int)c.ProductionZone,
                c.DefaultTaxCodeId, c.Sort, c.IsActive, counts.GetValueOrDefault(c.Id)))
            .OrderBy(c => c.Path, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<InventoryResult> SaveCategoryAsync(Guid? id, SaveCategoryRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 80)
        {
            return InventoryResult.Fail("category.name", "Enter a name (up to 80 characters).");
        }

        var all = await db.Set<Category>().Where(c => !c.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
        if (r.ParentId is { } parent)
        {
            // The parent must exist and must not be the category itself or one of its children.
            var byId = all.ToDictionary(c => c.Id);
            if (!byId.ContainsKey(parent))
            {
                return InventoryResult.Fail("category.parent", "Choose an existing parent category.");
            }

            for (Guid? walk = parent; walk is { } w; walk = byId.GetValueOrDefault(w)?.ParentId)
            {
                if (w == id)
                {
                    return InventoryResult.Fail("category.cycle", "A category can't be inside itself.");
                }
            }
        }

        var name = r.Name.Trim();
        if (all.Any(c => c.ParentId == r.ParentId && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase) && c.Id != id))
        {
            return InventoryResult.Fail("category.name_taken", "There is already a category with this name here.");
        }

        if (!Enum.IsDefined(typeof(ProductionZone), r.ProductionZone))
        {
            return InventoryResult.Fail("category.zone", "Choose the production zone.");
        }

        Category row;
        if (id is null)
        {
            row = new Category(name, r.ParentId);
            db.Add(row);
        }
        else
        {
            row = all.First(c => c.Id == id);
            row.Rename(name);
            row.ParentId = r.ParentId;
        }

        row.ShowOnPos = r.ShowOnPos;
        row.ProductionZone = (ProductionZone)r.ProductionZone;
        row.DefaultTaxCodeId = r.DefaultTaxCodeId;
        row.Sort = r.Sort;
        row.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(row.Id);
    }

    private static string PathOf(Category c, Dictionary<Guid, Category> byId)
    {
        var parts = new List<string> { c.Name };
        var seen = new HashSet<Guid> { c.Id };
        for (var p = c.ParentId; p is { } pid && byId.TryGetValue(pid, out var parent) && seen.Add(pid); p = parent.ParentId)
        {
            parts.Insert(0, parent.Name);
        }

        return string.Join(" › ", parts);
    }

    // ---- warehouses & bins ------------------------------------------------------------------

    public async Task<IReadOnlyList<WarehouseDto>> ListWarehousesAsync(bool includeTransit = false, CancellationToken ct = default)
    {
        var names = (await branches.ListActiveAsync(ct).ConfigureAwait(false)).ToDictionary(b => b.Id, b => b.Name);
        return (await db.Set<Warehouse>().AsNoTracking()
                .Where(w => !w.IsDeleted && (includeTransit || w.Kind != WarehouseKind.Transit))
                .OrderBy(w => w.BranchId).ThenBy(w => w.Sort).ThenBy(w => w.Name).ToListAsync(ct).ConfigureAwait(false))
            .Select(w => ToDto(w, names)).ToList();
    }

    public async Task<InventoryResult> SaveWarehouseAsync(Guid? id, SaveWarehouseRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Code) || r.Code.Trim().Length > 10 || string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 80)
        {
            return InventoryResult.Fail("warehouse.name", "Enter a code (up to 10) and a name (up to 80).");
        }

        if (!Enum.IsDefined(typeof(WarehouseKind), r.Kind) || r.Kind == (int)WarehouseKind.Transit)
        {
            return InventoryResult.Fail("warehouse.kind", "Choose the kind of warehouse.");
        }

        if (r.BranchId is { } branch && !(await branches.ListActiveAsync(ct).ConfigureAwait(false)).Any(b => b.Id == branch))
        {
            return InventoryResult.Fail("warehouse.branch", "Choose an active branch.");
        }

        var code = r.Code.Trim().ToUpperInvariant();
        if (await db.Set<Warehouse>().AnyAsync(w => w.Code == code && w.Id != id, ct).ConfigureAwait(false))
        {
            return InventoryResult.Fail("warehouse.code_taken", "Another warehouse already uses this code.");
        }

        Warehouse row;
        if (id is null)
        {
            row = new Warehouse(code, r.Name, r.BranchId, (WarehouseKind)r.Kind);
            db.Add(row);
        }
        else
        {
            row = await db.Set<Warehouse>().FirstAsync(w => w.Id == id, ct).ConfigureAwait(false);
            if (row.Kind == WarehouseKind.Transit)
            {
                return InventoryResult.Fail("warehouse.kind", "The in-transit warehouse is managed by the system.");
            }

            row.Rename(r.Name);
            row.BranchId = r.BranchId;
            row.Kind = (WarehouseKind)r.Kind;
        }

        row.Address = string.IsNullOrWhiteSpace(r.Address) ? null : r.Address.Trim();
        row.AllowSales = r.AllowSales;
        row.AllowNegative = r.AllowNegative;
        row.Sort = r.Sort;
        row.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(row.Id);
    }

    public async Task<IReadOnlyList<BinDto>> ListBinsAsync(Guid warehouseId, CancellationToken ct = default) =>
        await db.Set<Bin>().AsNoTracking().Where(b => b.WarehouseId == warehouseId && !b.IsDeleted).OrderBy(b => b.Code)
            .Select(b => new BinDto(b.Id, b.WarehouseId, b.Code, b.Description)).ToListAsync(ct).ConfigureAwait(false);

    public async Task<InventoryResult> SaveBinAsync(Guid? id, SaveBinRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Code) || r.Code.Trim().Length > 20)
        {
            return InventoryResult.Fail("bin.code", "Enter a location code (up to 20 characters).");
        }

        if (!await db.Set<Warehouse>().AnyAsync(w => w.Id == r.WarehouseId && !w.IsDeleted, ct).ConfigureAwait(false))
        {
            return InventoryResult.Fail("bin.warehouse", "Choose the warehouse.");
        }

        var code = r.Code.Trim().ToUpperInvariant();
        if (await db.Set<Bin>().AnyAsync(b => b.WarehouseId == r.WarehouseId && b.Code == code && b.Id != id, ct).ConfigureAwait(false))
        {
            return InventoryResult.Fail("bin.code_taken", "This location already exists in the warehouse.");
        }

        Bin row;
        if (id is null)
        {
            row = new Bin(r.WarehouseId, code, r.Description);
            db.Add(row);
        }
        else
        {
            row = await db.Set<Bin>().FirstAsync(b => b.Id == id, ct).ConfigureAwait(false);
            row.Description = r.Description;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(row.Id);
    }

    // ---- user access ------------------------------------------------------------------------

    public async Task<IReadOnlyList<UserWarehouseDto>> ListUserWarehousesAsync(Guid userId, CancellationToken ct = default)
    {
        var rows = await db.Set<UserWarehouse>().AsNoTracking().Where(u => u.UserId == userId && !u.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
        var warehouses = await db.Set<Warehouse>().AsNoTracking().Where(w => rows.Select(r => r.WarehouseId).Contains(w.Id))
            .ToDictionaryAsync(w => w.Id, ct).ConfigureAwait(false);
        return rows.Where(r => warehouses.ContainsKey(r.WarehouseId))
            .Select(r => new UserWarehouseDto(r.WarehouseId, warehouses[r.WarehouseId].Name, warehouses[r.WarehouseId].BranchId, r.IsDefault, r.CanSell, r.CanReceive, r.CanTransfer))
            .OrderBy(r => r.WarehouseName).ToList();
    }

    /// <summary>Replaces a user's warehouses. At most one default per branch (central warehouses count as one group).</summary>
    public async Task<InventoryResult> SaveUserWarehousesAsync(Guid userId, SaveUserWarehousesRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var ids = r.Warehouses.Select(w => w.WarehouseId).Distinct().ToList();
        var warehouses = await db.Set<Warehouse>().Where(w => ids.Contains(w.Id) && !w.IsDeleted && w.Kind != WarehouseKind.Transit)
            .ToDictionaryAsync(w => w.Id, ct).ConfigureAwait(false);
        if (warehouses.Count != ids.Count)
        {
            return InventoryResult.Fail("access.warehouse", "One of the warehouses doesn't exist.");
        }

        if (r.Warehouses.Where(w => w.IsDefault).GroupBy(w => warehouses[w.WarehouseId].BranchId).Any(g => g.Count() > 1))
        {
            return InventoryResult.Fail("access.default", "Choose only one default warehouse per branch.");
        }

        var existing = await db.Set<UserWarehouse>().Where(u => u.UserId == userId).ToListAsync(ct).ConfigureAwait(false);
        foreach (var gone in existing.Where(e => !ids.Contains(e.WarehouseId) && !e.IsDeleted))
        {
            db.Remove(gone);
        }

        foreach (var w in r.Warehouses.DistinctBy(w => w.WarehouseId))
        {
            var row = existing.FirstOrDefault(e => e.WarehouseId == w.WarehouseId);
            if (row is null)
            {
                row = new UserWarehouse(userId, w.WarehouseId);
                db.Add(row);
            }

            row.IsDeleted = false;
            row.IsDefault = w.IsDefault;
            row.CanSell = w.CanSell;
            row.CanReceive = w.CanReceive;
            row.CanTransfer = w.CanTransfer;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok();
    }

    /// <summary>The warehouses a user may use: admins every active one, others only their assigned ones.</summary>
    public async Task<IReadOnlyList<UserWarehouseDto>> WarehousesForUserAsync(Guid userId, bool isAdmin, CancellationToken ct = default)
    {
        if (!isAdmin)
        {
            return (await ListUserWarehousesAsync(userId, ct).ConfigureAwait(false)).ToList();
        }

        var own = (await ListUserWarehousesAsync(userId, ct).ConfigureAwait(false)).ToDictionary(w => w.WarehouseId);
        return (await ListWarehousesAsync(ct: ct).ConfigureAwait(false)).Where(w => w.IsActive)
            .Select(w => own.TryGetValue(w.Id, out var mine) ? mine : new UserWarehouseDto(w.Id, w.Name, w.BranchId, false, true, true, true))
            .ToList();
    }

    private static WarehouseDto ToDto(Warehouse w, Dictionary<Guid, string> branchNames) =>
        new(w.Id, w.Code, w.Name, w.BranchId, w.BranchId is { } b ? branchNames.GetValueOrDefault(b) : null, (int)w.Kind, w.Address,
            w.AllowSales, w.AllowNegative, w.Sort, w.IsActive);
}
