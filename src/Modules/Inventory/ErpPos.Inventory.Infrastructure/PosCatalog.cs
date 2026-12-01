using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Inventory.Infrastructure;

/// <summary>The POS catalogue: products marked "show on POS" (and their categories), with variants and barcodes.</summary>
internal static class PosCatalog
{
    public static async Task<PosCatalogDto> BuildAsync(ErpPosDbContext db, CancellationToken ct)
    {
        // Today's plates of the day: their own products are hidden from the POS on every other day.
        var today = DateOnly.FromDateTime(DateTime.Now);
        var specialIds = await db.Set<DailySpecial>().AsNoTracking().Where(s => s.Date == today && s.Status == DailySpecialStatus.Active)
            .Select(s => s.ProductId).ToListAsync(ct).ConfigureAwait(false);
        var products = await db.Set<Product>().AsNoTracking()
            .Where(p => !p.IsDeleted && p.IsActive && (p.ShowOnPos || specialIds.Contains(p.Id)) && p.Kind != ProductKind.Ingredient)
            .OrderBy(p => p.Name).ToListAsync(ct).ConfigureAwait(false);
        var ids = products.Select(p => p.Id).ToList();
        var variants = (await db.Set<Variant>().AsNoTracking().Where(v => ids.Contains(v.ProductId) && v.IsActive && !v.IsDeleted)
            .OrderBy(v => v.Sort).ToListAsync(ct).ConfigureAwait(false)).ToLookup(v => v.ProductId);
        var barcodes = (await db.Set<Barcode>().AsNoTracking().Where(b => ids.Contains(b.ProductId) && !b.IsDeleted)
            .ToListAsync(ct).ConfigureAwait(false)).ToLookup(b => b.ProductId);
        var withOptions = (await db.Set<OptionGroup>().AsNoTracking().Where(g => ids.Contains(g.ProductId) && !g.IsDeleted)
            .Select(g => g.ProductId).Distinct().ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
        var categoryIds = products.Where(p => p.CategoryId != null).Select(p => p.CategoryId!.Value).Distinct().ToList();
        var categories = await db.Set<Category>().AsNoTracking().Where(c => categoryIds.Contains(c.Id) && c.IsActive && c.ShowOnPos)
            .OrderBy(c => c.Sort).ThenBy(c => c.Name).Select(c => new PosCategoryDto(c.Id, c.Name, c.ParentId, c.Sort)).ToListAsync(ct).ConfigureAwait(false);
        if (specialIds.Count > 0)
        {
            // First on the product bar (the till shows its own translated name for this category).
            categories.Insert(0, new PosCategoryDto(DailySpecialApi.CategoryId, "★", null, int.MinValue));
        }

        return new PosCatalogDto(categories, products.Select(p => new PosProductDto(p.Id, p.Code, p.Name,
            specialIds.Contains(p.Id) ? DailySpecialApi.CategoryId : p.CategoryId, (int)p.Kind, p.SalePrice, p.PriceIncludesTax,
            p.PosColor, p.TrackStock, withOptions.Contains(p.Id),
            variants[p.Id].Select(v => new PosVariantDto(v.Id, v.Code, v.Label, v.SalePrice ?? p.SalePrice)).ToList(),
            barcodes[p.Id].Select(b => new PosBarcodeDto(b.Value, b.VariantId, b.QtyPerUnit)).ToList())).ToList());
    }
}
