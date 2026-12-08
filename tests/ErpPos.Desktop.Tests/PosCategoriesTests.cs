using ErpPos.Desktop.Pages;
using ErpPos.Inventory.Contracts;

namespace ErpPos.Desktop.Tests;

/// <summary>POS category bars as in ERP SaaS: top level, subcategory bar, a parent shows its subcategories' products.</summary>
public sealed class PosCategoriesTests
{
    private static readonly Guid Drinks = Guid.NewGuid(), Hot = Guid.NewGuid(), Coffee = Guid.NewGuid(), Food = Guid.NewGuid();

    private static readonly PosCatalogDto Catalog = new(
    [
        new PosCategoryDto(Drinks, "Drinks", null, 1),
        new PosCategoryDto(Hot, "Hot drinks", Drinks, 2),
        new PosCategoryDto(Coffee, "Coffee", Hot, 3),
        new PosCategoryDto(Food, "Food", null, 4),
    ], []);

    [Fact]
    public void TheMainBarShowsOnlyTopLevelCategories() =>
        Assert.Equal([null, Drinks, Food], PosCategories.TopLevel(Catalog).Select(c => c.Id));

    [Fact]
    public void TheSecondBarShowsTheChildrenOrNothing()
    {
        Assert.Equal([null, Hot], PosCategories.Children(Catalog, Drinks).Select(c => c.Id)); // "All subcategories" first
        Assert.Empty(PosCategories.Children(Catalog, Food));
        Assert.Empty(PosCategories.Children(Catalog, null));
    }

    [Fact]
    public void ACategoryIncludesAllItsSubcategories()
    {
        Assert.Equal([Drinks, Hot, Coffee], PosCategories.WithDescendants(Catalog, Drinks)!.OrderBy(Order));
        Assert.Equal([Food], PosCategories.WithDescendants(Catalog, Food)!);
        Assert.Null(PosCategories.WithDescendants(Catalog, null));

        static int Order(Guid id) => id == Drinks ? 0 : id == Hot ? 1 : 2;
    }
}
