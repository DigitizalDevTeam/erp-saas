using ErpPos.Inventory.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// POS category bars as in ERP SaaS: the main bar shows "All" + top-level categories; picking one that has
/// subcategories shows a second bar ("All subcategories" + its children). A category shows its own products
/// and those of all its subcategories (ERP SaaS resolvePosCategoryFilterIds).
/// </summary>
public static class PosCategories
{
    public static IReadOnlyList<OptionItem> TopLevel(PosCatalogDto catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var ids = catalog.Categories.Select(c => c.Id).ToHashSet();
        return
        [
            new OptionItem(null, "Pos_AllProducts"),
            .. catalog.Categories
                .Where(c => c.ParentId is null || !ids.Contains(c.ParentId.Value)) // an orphan shows at the top
                .Select(Item),
        ];
    }

    /// <summary>"All subcategories" + the direct children; empty when the category has none (bar hidden).</summary>
    public static IReadOnlyList<OptionItem> Children(PosCatalogDto catalog, Guid? parentId)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (parentId is null)
        {
            return [];
        }

        var children = catalog.Categories.Where(c => c.ParentId == parentId).Select(Item).ToList();
        return children.Count == 0 ? [] : [new OptionItem(null, "Pos_AllSubcategories"), .. children];
    }

    /// <summary>The category and all its subcategories, any depth; null = all products.</summary>
    public static HashSet<Guid>? WithDescendants(PosCatalogDto catalog, Guid? categoryId)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (categoryId is not { } id)
        {
            return null;
        }

        var result = new HashSet<Guid> { id };
        var queue = new Queue<Guid>([id]);
        while (queue.TryDequeue(out var current))
        {
            foreach (var child in catalog.Categories.Where(c => c.ParentId == current && result.Add(c.Id)))
            {
                queue.Enqueue(child.Id);
            }
        }

        return result;
    }

    private static OptionItem Item(PosCategoryDto c) =>
        new(c.Id, c.Id == DailySpecialApi.CategoryId ? "Special_Category" : c.Name);
}
