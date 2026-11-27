using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Inventory.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// The product form's Variants / Options / Kit / Recipe tabs (PRODUCTS-INVENTORY §2.3–2.6).
/// Each tab saves on its own, because each is its own server call and only exists once the product is saved.
/// </summary>
public sealed partial class ProductCompositionEditor(IdentityApi api, Action<InventoryResult?> report) : ObservableObject
{
    private Guid _productId;

    private Guid _baseUnitId;

    /// <summary>Products that can be a component, choice or ingredient (everything active except this one).</summary>
    public ObservableCollection<ProductSummary> Parts { get; } = [];

    /// <summary>Units for the quantity of a part (the server checks it converts to the part's unit).</summary>
    public ObservableCollection<OptionItem> Units { get; } = [];

    public ObservableCollection<AttributeRow> Attributes { get; } = [];

    public ObservableCollection<VariantRow> Variants { get; } = [];

    public ObservableCollection<OptionGroupRow> Groups { get; } = [];

    public ObservableCollection<PartRow> KitComponents { get; } = [];

    public ObservableCollection<PartRow> RecipeLines { get; } = [];

    /// <summary>Earlier versions of the recipe, newest first ("v1 · Retired").</summary>
    public ObservableCollection<string> RecipeHistory { get; } = [];

    /// <summary>False for a product not saved yet: the tabs explain that it must be saved first.</summary>
    [ObservableProperty]
    public partial bool IsLoaded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanHaveVariants), nameof(HasOwnStock), nameof(CanHaveOptions), nameof(IsKit), nameof(IsComposite))]
    public partial int Kind { get; set; }

    public bool CanHaveVariants => Kind is 0;

    /// <summary>Stock items and ingredients keep stock, so they have min / max rules.</summary>
    public bool HasOwnStock => Kind is 0 or 2;

    public bool CanHaveOptions => Kind is 0 or 3 or 4;

    public bool IsKit => Kind is 3;

    public bool IsComposite => Kind is 4;

    [ObservableProperty]
    public partial double RecipeYield { get; set; } = 1;

    [ObservableProperty]
    public partial OptionItem? RecipeYieldUnit { get; set; }

    [ObservableProperty]
    public partial string? RecipeNote { get; set; }

    /// <summary>"Draft · v2", "Approved · v1" or empty for a product without a recipe.</summary>
    [ObservableProperty]
    public partial string? RecipeStatus { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApprove))]
    public partial Guid? DraftRecipeId { get; set; }

    public bool CanApprove => DraftRecipeId is not null;

    /// <summary>Min / max / reorder per warehouse (first entry: all warehouses) and variant (first: all variants).</summary>
    public ObservableCollection<StockRuleRow> Rules { get; } = [];

    public ObservableCollection<OptionItem> RuleWarehouses { get; } = [];

    public ObservableCollection<OptionItem> RuleVariants { get; } = [];

    [ObservableProperty]
    public partial bool RuleHasVariants { get; set; }

    public void Clear()
    {
        _productId = Guid.Empty;
        IsLoaded = false;
        Attributes.Clear();
        Variants.Clear();
        Groups.Clear();
        KitComponents.Clear();
        RecipeLines.Clear();
        RecipeHistory.Clear();
        Rules.Clear();
        (RecipeStatus, DraftRecipeId, RecipeNote, RecipeYield) = (null, null, null, 1);
    }

    /// <summary>Loads what the product is made of / offers; <paramref name="units"/> are the active units.</summary>
    public async Task LoadAsync(Guid productId, int kind, Guid baseUnitId, IEnumerable<OptionItem> units)
    {
        Clear();
        _productId = productId;
        _baseUnitId = baseUnitId;
        Kind = kind;
        Units.ReplaceAll(units.Where(u => u.Id is not null));
        Parts.ReplaceAll((await api.GetAsync<List<ProductSummary>>(InventoryApi.Products).ConfigureAwait(true) ?? []).Where(p => p.Id != productId));
        var c = await api.GetAsync<CompositionDto>(CompositionApi.Composition(productId)).ConfigureAwait(true);
        if (c is null)
        {
            return;
        }

        foreach (var a in c.Attributes)
        {
            Attributes.Add(new AttributeRow { Name = a.Name, Values = string.Join(", ", a.Values) });
        }

        foreach (var v in c.Variants)
        {
            Variants.Add(new VariantRow(v.Id, v.Label) { Code = v.Code, SalePrice = (double?)v.SalePrice, CostPrice = (double?)v.CostPrice, IsActive = v.IsActive });
        }

        foreach (var g in c.OptionGroups)
        {
            var group = new OptionGroupRow { Id = g.Id, Name = g.Name, Required = g.Required, MinChoices = g.MinChoices, MaxChoices = g.MaxChoices };
            foreach (var ch in g.Choices)
            {
                group.Choices.Add(Row(ch.ProductId, ch.Qty, ch.UnitId, ch.Id, ch.Price));
            }

            Groups.Add(group);
        }

        foreach (var k in c.KitComponents)
        {
            KitComponents.Add(Row(k.ProductId, k.Qty, k.UnitId));
        }

        // The recipe for the whole product (variant-specific recipes come later with the variant picker).
        var recipes = c.Recipes.Where(r => r.VariantId is null).OrderByDescending(r => r.Version).ToList();
        if (recipes.FirstOrDefault() is { } latest)
        {
            var t = LocalizationManager.Instance;
            (RecipeYield, RecipeNote) = ((double)latest.YieldQty, latest.Note);
            RecipeYieldUnit = Units.FirstOrDefault(u => u.Id == latest.YieldUnitId);
            RecipeStatus = $"{t["RecipeStatus_" + latest.Status]} · v{latest.Version}";
            DraftRecipeId = latest.Status == 0 ? latest.Id : null;
            foreach (var l in latest.Lines)
            {
                var line = Row(l.ProductId, l.Qty, l.UnitId, l.Id);
                line.LossPct = (double)l.LossPct;
                foreach (var alt in l.Alternatives)
                {
                    line.Alternatives.Add(Row(alt.ProductId, alt.Qty, alt.UnitId, alt.Id));
                }

                RecipeLines.Add(line);
            }

            foreach (var old in recipes.Skip(1))
            {
                RecipeHistory.Add($"v{old.Version} · {t["RecipeStatus_" + old.Status]}");
            }
        }
        else
        {
            RecipeYieldUnit = Units.FirstOrDefault(u => u.Id == baseUnitId);
        }


        await LoadRulesAsync(c.Variants).ConfigureAwait(true);
        IsLoaded = true;
    }

    private PartRow Row(Guid productId, decimal qty, Guid unitId, Guid? id = null, decimal? price = null) =>
        new(Units) { Id = id, Product = Parts.FirstOrDefault(p => p.Id == productId), Qty = (double)qty, Unit = Units.FirstOrDefault(u => u.Id == unitId), Price = (double?)price };

    private PartRow NewRow() => new(Units) { Qty = 1 };

    // ---- stock rules --------------------------------------------------------------------------

    private async Task LoadRulesAsync(IReadOnlyList<VariantDto> variants)
    {
        RuleWarehouses.ReplaceAll([new OptionItem(null, "Rules_AllWarehouses"), .. (await api.GetAsync<List<WarehouseDto>>(InventoryApi.Warehouses).ConfigureAwait(true) ?? [])
            .Where(w => w.IsActive && w.Kind != 4).Select(w => new OptionItem(w.Id, w.Name))]);
        RuleVariants.ReplaceAll([new OptionItem(null, "Rules_AllVariants"), .. variants.Where(v => v.IsActive).Select(v => new OptionItem(v.Id, v.Label))]);
        RuleHasVariants = RuleVariants.Count > 1;
        foreach (var r in await api.GetAsync<List<StockRuleDto>>(StockRuleApi.Rules(_productId)).ConfigureAwait(true) ?? [])
        {
            Rules.Add(new StockRuleRow(RuleWarehouses, RuleVariants)
            {
                Warehouse = RuleWarehouses.FirstOrDefault(w => w.Id == r.WarehouseId) ?? RuleWarehouses[0],
                Variant = RuleVariants.FirstOrDefault(v => v.Id == r.VariantId) ?? RuleVariants[0],
                Min = (double)r.MinQty,
                Max = (double?)r.MaxQty,
                Reorder = (double?)r.ReorderQty,
            });
        }
    }

    [RelayCommand]
    private void AddRule() => Rules.Add(new StockRuleRow(RuleWarehouses, RuleVariants) { Warehouse = RuleWarehouses.FirstOrDefault(), Variant = RuleVariants.FirstOrDefault() });

    [RelayCommand]
    private void RemoveRule(StockRuleRow? row)
    {
        if (row is not null)
        {
            Rules.Remove(row);
        }
    }

    [RelayCommand]
    private Task SaveRulesAsync() => SaveAsync(HttpMethod.Put, StockRuleApi.Rules(_productId), new SaveStockRulesRequest(
        Rules.Select(r => new StockRuleDto(r.Variant?.Id, r.Warehouse?.Id, (decimal)r.Min, (decimal?)r.Max, r.Reorder is > 0 ? (decimal?)r.Reorder : null)).ToList()));

    // ---- variants -----------------------------------------------------------------------------

    [RelayCommand]
    private void AddAttribute() => Attributes.Add(new AttributeRow());

    [RelayCommand]
    private void RemoveAttribute(AttributeRow? row)
    {
        if (row is not null)
        {
            Attributes.Remove(row);
        }
    }

    [RelayCommand]
    private Task SaveVariantsAsync() => SaveAsync(HttpMethod.Put, CompositionApi.Variants(_productId), new SaveVariantsRequest(
        Attributes.Where(a => !string.IsNullOrWhiteSpace(a.Name))
            .Select(a => new AttributeDto(a.Name!.Trim(), (a.Values ?? string.Empty).Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
            .ToList(),
        Variants.Select(v => new VariantDto(v.Id, v.Code ?? string.Empty, v.Label, (decimal?)v.SalePrice, (decimal?)v.CostPrice, v.IsActive)).ToList()));

    // ---- options ------------------------------------------------------------------------------

    [RelayCommand]
    private void AddGroup() => Groups.Add(new OptionGroupRow { MaxChoices = 1 });

    [RelayCommand]
    private void RemoveGroup(OptionGroupRow? row)
    {
        if (row is not null)
        {
            Groups.Remove(row);
        }
    }

    [RelayCommand]
    private void AddChoice(OptionGroupRow? group) => group?.Choices.Add(NewRow());

    [RelayCommand]
    private void RemoveChoice(PartRow? row)
    {
        foreach (var g in Groups)
        {
            if (row is not null && g.Choices.Remove(row))
            {
                return;
            }
        }
    }

    [RelayCommand]
    private Task SaveOptionsAsync() => SaveAsync(HttpMethod.Put, CompositionApi.Options(_productId), new SaveOptionsRequest(
        Groups.Select((g, i) => new OptionGroupDto(g.Id, g.Name ?? string.Empty, g.Required, (int)g.MinChoices, (int)g.MaxChoices, i,
            g.Choices.Where(c => c.Product is not null).Select((c, j) => new OptionChoiceDto(c.Id, c.Product!.Id, null, null, (decimal)c.Qty,
                c.Unit?.Id ?? c.Product.BaseUnitId, (decimal?)c.Price, j)).ToList())).ToList()));

    // ---- kit ----------------------------------------------------------------------------------

    [RelayCommand]
    private void AddComponent() => KitComponents.Add(NewRow());

    [RelayCommand]
    private void RemoveComponent(PartRow? row)
    {
        if (row is not null)
        {
            KitComponents.Remove(row);
        }
    }

    [RelayCommand]
    private Task SaveKitAsync() => SaveAsync(HttpMethod.Put, CompositionApi.Kit(_productId), new SaveKitRequest(
        KitComponents.Where(c => c.Product is not null)
            .Select(c => new KitComponentDto(c.Product!.Id, null, null, (decimal)c.Qty, c.Unit?.Id ?? c.Product.BaseUnitId)).ToList()));

    // ---- recipe -------------------------------------------------------------------------------

    [RelayCommand]
    private void AddIngredient() => RecipeLines.Add(NewRow());

    [RelayCommand]
    private void RemoveIngredient(PartRow? row)
    {
        if (row is null || RecipeLines.Remove(row))
        {
            return;
        }

        foreach (var line in RecipeLines)
        {
            if (line.Alternatives.Remove(row))
            {
                return;
            }
        }
    }

    [RelayCommand]
    private void AddAlternative(PartRow? line) => line?.Alternatives.Add(NewRow());

    [RelayCommand]
    private Task SaveRecipeAsync() => SaveAsync(HttpMethod.Post, CompositionApi.Recipes(_productId), new SaveRecipeRequest(
        null, (decimal)RecipeYield, RecipeYieldUnit?.Id ?? Guid.Empty, RecipeNote,
        RecipeLines.Where(l => l.Product is not null).Select(l => new RecipeLineDto(null, l.Product!.Id, null, null, (decimal)l.Qty,
            l.Unit?.Id ?? l.Product.BaseUnitId, (decimal)l.LossPct,
            l.Alternatives.Where(a => a.Product is not null)
                .Select(a => new RecipeAlternativeDto(null, a.Product!.Id, null, (decimal)a.Qty, a.Unit?.Id ?? a.Product.BaseUnitId)).ToList())).ToList()));

    [RelayCommand]
    private async Task ApproveRecipeAsync()
    {
        if (DraftRecipeId is { } id)
        {
            await SaveAsync(HttpMethod.Post, CompositionApi.ApproveRecipe(id), new { }).ConfigureAwait(true);
        }
    }

    private async Task SaveAsync(HttpMethod method, string route, object body)
    {
        try
        {
            var result = await api.SendJsonAsync<InventoryResult>(method, route, body).ConfigureAwait(true);
            report(result);
            if (result is { Success: true })
            {
                var units = Units.ToList();
                await LoadAsync(_productId, Kind, _baseUnitId, units).ConfigureAwait(true);
            }
        }
        catch (HttpRequestException)
        {
            report(null);
        }
    }
}

/// <summary>A variant attribute: name and its values separated by commas ("S, M, L").</summary>
public sealed partial class AttributeRow : ObservableObject
{
    [ObservableProperty]
    public partial string? Name { get; set; }

    [ObservableProperty]
    public partial string? Values { get; set; }
}

/// <summary>A generated variant; code, prices and active can be changed.</summary>
public sealed partial class VariantRow(Guid id, string label) : ObservableObject
{
    public Guid Id { get; } = id;

    public string Label { get; } = label;

    [ObservableProperty]
    public partial string? Code { get; set; }

    /// <summary>Empty = the product's price.</summary>
    [ObservableProperty]
    public partial double? SalePrice { get; set; }

    [ObservableProperty]
    public partial double? CostPrice { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; } = true;
}

/// <summary>An option group: "Extras" with min / max choices.</summary>
public sealed partial class OptionGroupRow : ObservableObject
{
    public Guid? Id { get; init; }

    public ObservableCollection<PartRow> Choices { get; } = [];

    [ObservableProperty]
    public partial string? Name { get; set; }

    [ObservableProperty]
    public partial bool Required { get; set; }

    [ObservableProperty]
    public partial double MinChoices { get; set; }

    /// <summary>0 = no limit.</summary>
    [ObservableProperty]
    public partial double MaxChoices { get; set; }
}

/// <summary>A product with a quantity: kit component, option choice, recipe ingredient or its alternative.</summary>
public sealed partial class PartRow(IReadOnlyList<OptionItem> units) : ObservableObject
{
    public IReadOnlyList<OptionItem> Units { get; } = units;

    public Guid? Id { get; init; }

    /// <summary>Other ingredients the cashier may swap this one for (recipe lines only).</summary>
    public ObservableCollection<PartRow> Alternatives { get; } = [];

    [ObservableProperty]
    public partial ProductSummary? Product { get; set; }

    [ObservableProperty]
    public partial double Qty { get; set; } = 1;

    [ObservableProperty]
    public partial OptionItem? Unit { get; set; }

    /// <summary>Option choices: extra price; empty = free.</summary>
    [ObservableProperty]
    public partial double? Price { get; set; }

    /// <summary>Recipe lines: waste / loss %.</summary>
    [ObservableProperty]
    public partial double LossPct { get; set; }

    // A new part starts in its own unit.
    partial void OnProductChanged(ProductSummary? value)
    {
        if (value is not null && (Unit is null || Id is null))
        {
            Unit = Units.FirstOrDefault(u => u.Id == value.BaseUnitId) ?? Unit;
        }
    }
}

/// <summary>A stock rule row: where, which variant, min / max / reorder (empty max and reorder = not used).</summary>
public sealed partial class StockRuleRow(IReadOnlyList<OptionItem> warehouses, IReadOnlyList<OptionItem> variants) : ObservableObject
{
    public IReadOnlyList<OptionItem> Warehouses { get; } = warehouses;

    public IReadOnlyList<OptionItem> Variants { get; } = variants;

    [ObservableProperty]
    public partial OptionItem? Warehouse { get; set; }

    [ObservableProperty]
    public partial OptionItem? Variant { get; set; }

    [ObservableProperty]
    public partial double Min { get; set; }

    [ObservableProperty]
    public partial double? Max { get; set; }

    [ObservableProperty]
    public partial double? Reorder { get; set; }
}
