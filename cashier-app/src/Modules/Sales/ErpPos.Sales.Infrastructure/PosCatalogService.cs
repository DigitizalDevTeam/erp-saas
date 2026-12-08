using ErpPos.Inventory.Contracts;
using ErpPos.Platform.Data;
using ErpPos.Sales.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Infrastructure;

/// <summary>The till's catalogue: Inventory's POS products with this till's branch prices applied.</summary>
public sealed class PosCatalogService(ErpPosDbContext db, IProductDirectory products, SalesSetupService setup)
{
    public async Task<PosCatalogDto> CatalogAsync(CancellationToken ct = default)
    {
        var till = await setup.CurrentTillAsync(ct).ConfigureAwait(false);
        var catalog = await products.PosCatalogAsync(till?.WarehouseId, ct).ConfigureAwait(false); // stock of the till's warehouse
        if (till is null)
        {
            return catalog;
        }

        var prices = await db.Set<BranchPrice>().AsNoTracking().Where(b => b.BranchId == till.BranchId && !b.IsDeleted)
            .ToDictionaryAsync(b => (b.ProductId, b.VariantId), b => b.Price, ct).ConfigureAwait(false);
        if (prices.Count == 0)
        {
            return catalog;
        }

        return catalog with
        {
            Products = catalog.Products.Select(p => p with
            {
                Price = prices.GetValueOrDefault((p.Id, Guid.Empty), p.Price),
                Variants = p.Variants.Select(v => v with
                {
                    Price = prices.TryGetValue((p.Id, v.Id), out var vp) ? vp : prices.GetValueOrDefault((p.Id, Guid.Empty), v.Price),
                }).ToList(),
            }).ToList(),
        };
    }
}
