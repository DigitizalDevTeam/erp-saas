using System.Text.RegularExpressions;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>Products: list, form, barcodes and taxes (PRODUCTS-INVENTORY §3.2).</summary>
public sealed partial class ProductService(ErpPosDbContext db, IDocumentNumbering numbering, ITaxDirectory taxes, IClock clock)
{
    public async Task<IReadOnlyList<ProductSummary>> ListAsync(string? search, Guid? categoryId, int? kind, bool includeInactive, CancellationToken ct = default)
    {
        var q = db.Set<Product>().AsNoTracking().Where(p => !p.IsDeleted);
        if (!includeInactive)
        {
            q = q.Where(p => p.IsActive);
        }

        if (categoryId is { } c)
        {
            q = q.Where(p => p.CategoryId == c);
        }

        if (kind is { } k && Enum.IsDefined(typeof(ProductKind), k))
        {
            var pk = (ProductKind)k;
            q = q.Where(p => p.Kind == pk);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            var byBarcode = db.Set<Barcode>().Where(b => b.Value == s && !b.IsDeleted).Select(b => b.ProductId);
            q = q.Where(p => p.Name.Contains(s) || p.Code.Contains(s) || byBarcode.Contains(p.Id));
        }

        var rows = await q.OrderBy(p => p.Name).Take(2000).ToListAsync(ct).ConfigureAwait(false);
        return await SummariesAsync(rows, ct).ConfigureAwait(false);
    }

    public async Task<ProductDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var p = await db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct).ConfigureAwait(false);
        if (p is null)
        {
            return null;
        }

        var taxIds = await db.Set<ProductTax>().AsNoTracking().Where(t => t.ProductId == id && !t.IsDeleted).Select(t => t.TaxCodeId).ToListAsync(ct).ConfigureAwait(false);
        var barcodes = await db.Set<Barcode>().AsNoTracking().Where(b => b.ProductId == id && !b.IsDeleted).OrderBy(b => b.QtyPerUnit).ThenBy(b => b.Value)
            .Select(b => new BarcodeDto(b.Id, b.Value, b.UnitId, b.QtyPerUnit)).ToListAsync(ct).ConfigureAwait(false);
        return new ProductDto(p.Id, (int)p.Kind, p.Code, p.Name, p.Description, p.CategoryId, p.Brand, p.BaseUnitId, p.SaleUnitId,
            p.PurchaseUnitId, p.SalePrice, p.PriceIncludesTax, p.CostPrice, taxIds, p.ShowOnPos, p.PosColor, p.TrackStock, p.AllowNegative,
            (int)p.Tracking, (int)p.LotPolicy, p.ExpiryAlertDays, (int)p.SerialKind, p.WarrantyDays, (int)p.ProductionZone, p.PrepMinutes,
            p.IsActive, barcodes);
    }

    public async Task<ProductSummary?> FindByBarcodeAsync(string barcode, CancellationToken ct = default)
    {
        var value = barcode?.Trim() ?? string.Empty;
        var productId = await db.Set<Barcode>().AsNoTracking().Where(b => b.Value == value && !b.IsDeleted).Select(b => (Guid?)b.ProductId)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var product = productId is null ? null
            : await db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId && !p.IsDeleted, ct).ConfigureAwait(false);
        return product is null ? null : (await SummariesAsync([product], ct).ConfigureAwait(false))[0];
    }

    // ---- save -------------------------------------------------------------------------------

    public async Task<InventoryResult> SaveAsync(Guid? id, SaveProductRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var error = await ValidateAsync(id, r, ct).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        var kind = (ProductKind)r.Kind;
        Product p;
        if (id is null)
        {
            var code = string.IsNullOrWhiteSpace(r.Code)
                ? await numbering.NextAsync("product", DateOnly.FromDateTime(clock.UtcNow.UtcDateTime), null, ct).ConfigureAwait(false)
                : r.Code.Trim().ToUpperInvariant();
            if (await db.Set<Product>().AnyAsync(x => x.Code == code, ct).ConfigureAwait(false))
            {
                return InventoryResult.Fail("product.code_taken", "Another product already has this code.");
            }

            p = new Product(kind, code, r.Name, r.BaseUnitId);
            db.Add(p);
        }
        else
        {
            var found = await db.Set<Product>().FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct).ConfigureAwait(false);
            if (found is null)
            {
                return InventoryResult.Fail("product.not_found", "Product not found.");
            }

            p = found;
            if (!string.IsNullOrWhiteSpace(r.Code))
            {
                var code = r.Code.Trim().ToUpperInvariant();
                if (code != p.Code && await db.Set<Product>().AnyAsync(x => x.Code == code && x.Id != id, ct).ConfigureAwait(false))
                {
                    return InventoryResult.Fail("product.code_taken", "Another product already has this code.");
                }

                p.Code = code;
            }

            p.Rename(r.Name);
            p.Kind = kind;
            p.BaseUnitId = r.BaseUnitId;
        }

        p.Description = Clean(r.Description);
        p.CategoryId = r.CategoryId;
        p.Brand = Clean(r.Brand);
        p.SaleUnitId = r.SaleUnitId == r.BaseUnitId ? null : r.SaleUnitId;
        p.PurchaseUnitId = r.PurchaseUnitId == r.BaseUnitId ? null : r.PurchaseUnitId;
        p.SalePrice = Math.Round(r.SalePrice, Money.StoragePrecision);
        p.PriceIncludesTax = r.PriceIncludesTax;
        p.CostPrice = Math.Round(r.CostPrice, Money.StoragePrecision);
        p.ShowOnPos = r.ShowOnPos;
        p.PosColor = Clean(r.PosColor)?.ToUpperInvariant();

        // Kits, dishes and services never keep their own stock (their components do).
        var ownStock = Product.HasOwnStock(kind);
        p.TrackStock = ownStock && r.TrackStock;
        p.AllowNegative = p.TrackStock && r.AllowNegative && r.Tracking == (int)StockTracking.None;
        p.Tracking = p.TrackStock ? (StockTracking)r.Tracking : StockTracking.None;
        p.LotPolicy = (LotPolicy)r.LotPolicy;
        p.ExpiryAlertDays = p.Tracking == StockTracking.Lot ? r.ExpiryAlertDays : null;
        p.SerialKind = (SerialKind)r.SerialKind;
        p.WarrantyDays = p.Tracking == StockTracking.Serial ? r.WarrantyDays : null;
        p.ProductionZone = (ProductionZone)r.ProductionZone;
        p.PrepMinutes = r.PrepMinutes;
        p.IsActive = r.IsActive;

        await SyncTaxesAsync(p.Id, r.TaxCodeIds, ct).ConfigureAwait(false);
        await SyncBarcodesAsync(p.Id, r.Barcodes, ct).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return InventoryResult.Ok(p.Id);
    }

    private async Task<InventoryResult?> ValidateAsync(Guid? id, SaveProductRequest r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 150)
        {
            return InventoryResult.Fail("product.name", "Enter the product name (up to 150 characters).");
        }

        if (r.Code is { Length: > 30 })
        {
            return InventoryResult.Fail("product.code", "The code can have at most 30 characters.");
        }

        if (!Enum.IsDefined(typeof(ProductKind), r.Kind) || !Enum.IsDefined(typeof(StockTracking), r.Tracking)
            || !Enum.IsDefined(typeof(LotPolicy), r.LotPolicy) || !Enum.IsDefined(typeof(SerialKind), r.SerialKind)
            || !Enum.IsDefined(typeof(ProductionZone), r.ProductionZone))
        {
            return InventoryResult.Fail("product.kind", "Choose the kind of product.");
        }

        if (r.SalePrice < 0 || r.CostPrice < 0)
        {
            return InventoryResult.Fail("product.price", "Prices can't be negative.");
        }

        if (r.PrepMinutes is < 0 or > 600 || r.ExpiryAlertDays is < 0 or > 3650 || r.WarrantyDays is < 0 or > 36500)
        {
            return InventoryResult.Fail("product.days", "Check the minutes and days.");
        }

        if (Clean(r.PosColor) is { } color && !ColorPattern().IsMatch(color))
        {
            return InventoryResult.Fail("product.color", "The colour must look like #1F4E79.");
        }

        var units = await db.Set<Unit>().AsNoTracking().Where(u => !u.IsDeleted).ToDictionaryAsync(u => u.Id, ct).ConfigureAwait(false);
        if (!units.TryGetValue(r.BaseUnitId, out var baseUnit) || !baseUnit.IsActive)
        {
            return InventoryResult.Fail("product.unit", "Choose the stock unit.");
        }

        // Serial numbers are counted one by one.
        var trackable = Product.HasOwnStock((ProductKind)r.Kind) && r.TrackStock;
        if (trackable && r.Tracking == (int)StockTracking.Serial && baseUnit.Decimals > 0)
        {
            return InventoryResult.Fail("product.serial_unit", "Serial numbers need a whole-unit stock unit (e.g. un).");
        }

        foreach (var other in new[] { r.SaleUnitId, r.PurchaseUnitId }.OfType<Guid>().Where(u => u != r.BaseUnitId))
        {
            if (!units.TryGetValue(other, out var otherUnit))
            {
                return InventoryResult.Fail("product.unit", "Choose the stock unit.");
            }

            if (!await ConvertibleAsync(id, other, r.BaseUnitId, ct).ConfigureAwait(false))
            {
                return InventoryResult.Fail("product.unit_conversion", $"Add a conversion between {otherUnit.Symbol} and {baseUnit.Symbol} first.");
            }
        }

        if (r.CategoryId is { } c && !await db.Set<Category>().AnyAsync(x => x.Id == c && !x.IsDeleted, ct).ConfigureAwait(false))
        {
            return InventoryResult.Fail("product.category", "Choose an existing category.");
        }

        var activeTaxes = (await taxes.ListActiveAsync(ct).ConfigureAwait(false)).Select(t => t.Id).ToHashSet();
        if (r.TaxCodeIds.Any(t => !activeTaxes.Contains(t)))
        {
            return InventoryResult.Fail("product.tax", "Choose active taxes.");
        }

        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in r.Barcodes)
        {
            var value = b.Value?.Trim() ?? string.Empty;
            if (value.Length is 0 or > 50 || value.Any(char.IsWhiteSpace))
            {
                return InventoryResult.Fail("barcode.value", "Barcodes have up to 50 characters and no spaces.");
            }

            if (!values.Add(value))
            {
                return InventoryResult.Fail("barcode.duplicate", $"The barcode {value} is entered twice.");
            }

            if (b.QtyPerUnit <= 0 || !units.ContainsKey(b.UnitId))
            {
                return InventoryResult.Fail("barcode.qty", "Each barcode needs a unit and a quantity above zero.");
            }

            if (await db.Set<Barcode>().AnyAsync(x => x.Value == value && x.ProductId != id && !x.IsDeleted, ct).ConfigureAwait(false))
            {
                return InventoryResult.Fail("barcode.taken", $"The barcode {value} belongs to another product.");
            }
        }

        return null;
    }

    /// <summary>A global conversion (either direction) or one for this product links the two units.</summary>
    private Task<bool> ConvertibleAsync(Guid? productId, Guid a, Guid b, CancellationToken ct) =>
        db.Set<UnitConversion>().AnyAsync(c => !c.IsDeleted && (c.ProductId == null || c.ProductId == productId)
            && ((c.FromUnitId == a && c.ToUnitId == b) || (c.FromUnitId == b && c.ToUnitId == a)), ct);

    private async Task SyncTaxesAsync(Guid productId, IReadOnlyList<Guid> wanted, CancellationToken ct)
    {
        var rows = await db.Set<ProductTax>().Where(t => t.ProductId == productId).ToListAsync(ct).ConfigureAwait(false);
        foreach (var gone in rows.Where(t => !t.IsDeleted && !wanted.Contains(t.TaxCodeId)))
        {
            db.Remove(gone);
        }

        foreach (var taxId in wanted.Distinct())
        {
            var row = rows.FirstOrDefault(t => t.TaxCodeId == taxId);
            if (row is null)
            {
                db.Add(new ProductTax(productId, taxId));
            }
            else
            {
                row.IsDeleted = false;
            }
        }
    }

    private async Task SyncBarcodesAsync(Guid productId, IReadOnlyList<BarcodeDto> wanted, CancellationToken ct)
    {
        var rows = await db.Set<Barcode>().Where(b => b.ProductId == productId).ToListAsync(ct).ConfigureAwait(false);
        var values = wanted.Select(w => w.Value.Trim()).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in rows.Where(b => !b.IsDeleted && !values.Contains(b.Value)))
        {
            db.Remove(gone);
        }

        foreach (var w in wanted)
        {
            var value = w.Value.Trim();
            var row = rows.FirstOrDefault(b => b.Value == value);
            if (row is null)
            {
                db.Add(new Barcode(productId, value, w.UnitId, w.QtyPerUnit));
            }
            else
            {
                row.IsDeleted = false;
                row.UnitId = w.UnitId;
                row.QtyPerUnit = w.QtyPerUnit;
            }
        }
    }

    private async Task<IReadOnlyList<ProductSummary>> SummariesAsync(List<Product> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var categories = await db.Set<Category>().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct).ConfigureAwait(false);
        var units = await db.Set<Unit>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Symbol, ct).ConfigureAwait(false);
        var barcodes = (await db.Set<Barcode>().AsNoTracking().Where(b => ids.Contains(b.ProductId) && !b.IsDeleted)
                .Select(b => new { b.ProductId, b.Value, b.QtyPerUnit }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(b => b.ProductId).ToDictionary(g => g.Key, g => g.OrderBy(b => b.QtyPerUnit).First().Value);
        var taxes = (await db.Set<ProductTax>().AsNoTracking().Where(t => ids.Contains(t.ProductId) && !t.IsDeleted)
                .Select(t => new { t.ProductId, t.TaxCodeId }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(t => t.ProductId).ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)g.Select(t => t.TaxCodeId).ToList());
        var onHand = (await db.Set<StockBalance>().AsNoTracking().Where(b => ids.Contains(b.ProductId))
                .Select(b => new { b.ProductId, b.QtyOnHand }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(b => b.ProductId).ToDictionary(g => g.Key, g => g.Sum(b => b.QtyOnHand));
        return rows.Select(p => new ProductSummary(p.Id, p.Code, p.Name, (int)p.Kind, p.CategoryId is { } c ? categories.GetValueOrDefault(c) : null,
            units.GetValueOrDefault(p.BaseUnitId) ?? "?", p.SalePrice, p.PriceIncludesTax, p.TrackStock, p.ShowOnPos, p.IsActive,
            barcodes.GetValueOrDefault(p.Id), (int)p.Tracking, p.BaseUnitId, p.CostPrice, taxes.GetValueOrDefault(p.Id) ?? [],
            onHand.GetValueOrDefault(p.Id))).ToList();
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex ColorPattern();
}

public sealed class ProductDirectory(ProductService products, ErpPos.Platform.Data.ErpPosDbContext db) : IProductDirectory
{
    public Task<ProductSummary?> FindByBarcodeAsync(string barcode, CancellationToken cancellationToken = default) =>
        products.FindByBarcodeAsync(barcode, cancellationToken);

    public Task<PosCatalogDto> PosCatalogAsync(Guid? warehouseId = null, CancellationToken cancellationToken = default) => PosCatalog.BuildAsync(db, warehouseId, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, string>> CategoryNamesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        var rows = await db.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id) && p.CategoryId != null)
            .Join(db.Set<Category>().AsNoTracking(), p => p.CategoryId, c => c.Id, (p, c) => new { p.Id, c.Name })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.ToDictionary(r => r.Id, r => r.Name);
    }
}

public static class InventoryModule
{
    public static IServiceCollection AddInventoryModule(this IServiceCollection services)
    {
        services.AddSingleton<IModuleModel, InventoryModel>();
        services.AddScoped<InventorySetupService>();
        services.AddScoped<ProductService>();
        services.AddScoped<StockService>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudStockImporter, CloudStockImporter>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudImporter, WarehouseCloudImporter>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudImporter, UnitCloudImporter>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudImporter, CategoryCloudImporter>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudImporter, ProductCloudImporter>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudImporter, VariantCloudImporter>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudImporter, OptionCloudImporter>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudImporter, KitCloudImporter>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudImporter, RecipeCloudImporter>();
        services.AddScoped<ErpPos.Platform.Data.Platform.ICloudImporter, DailySpecialCloudImporter>();
        services.AddScoped<UnitConverter>();
        services.AddScoped<StockDocumentService>();
        services.AddScoped<TransferService>();
        services.AddScoped<CountService>();
        services.AddScoped<ConsumptionResolver>();
        services.AddScoped<CompositionService>();
        services.AddScoped<InventoryPrints>();
        services.AddScoped<ProductionService>();
        services.AddScoped<CostControlService>();
        services.AddScoped<DailySpecialService>();
        services.AddScoped<BuffetService>();
        services.AddScoped<StockRuleService>();
        services.AddScoped<LowStockMonitor>();
        services.AddScoped<IProductDirectory, ProductDirectory>();
        services.AddScoped<IStockGateway, StockGateway>();
        return services;
    }
}
