using ErpPos.Desktop.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Desktop.Tests;

/// <summary>The sidebar tree (erp-saas layout): dropdowns exist, names are unique, tabs can be opened.</summary>
public sealed class MenuTests
{
    private static List<NavItem> Items()
    {
        var services = new ServiceCollection();
        Menu.Register(services);
        return services.Where(d => d.ServiceType == typeof(NavItem)).Select(d => (NavItem)d.ImplementationInstance!).ToList();
    }

    [Fact]
    public void EveryEntryHangsUnderAnExistingDropdownOfItsOwnGroup()
    {
        var items = Items();
        var headers = items.Where(i => i.IsHeader).ToList();
        Assert.Equal(headers.Count, headers.Select(h => h.TitleKey).Distinct().Count());
        foreach (var item in items.Where(i => i.Parent is not null))
        {
            var parent = headers.SingleOrDefault(h => h.TitleKey == item.Parent);
            Assert.True(parent is not null, $"{item.TitleKey}: no dropdown {item.Parent}");
            Assert.Equal(parent!.Group, item.Group);
        }

        // No dropdown is empty, and the same entry is not registered twice.
        Assert.All(headers, h => Assert.Contains(items, i => i.Parent == h.TitleKey));
        Assert.Equal(items.Count, items.Distinct().Count());
    }

    [Fact]
    public void PagesOpenedOnATabCanSwitchTabs()
    {
        var wrong = Items().Where(i => !i.IsHeader && i.Tab is not null && !typeof(INavTarget).IsAssignableFrom(i.PageType))
            .Select(i => $"{i.TitleKey} → {i.PageType.Name}").ToList();
        Assert.True(wrong.Count == 0, "Pages without INavTarget: " + string.Join(", ", wrong));
    }
}
