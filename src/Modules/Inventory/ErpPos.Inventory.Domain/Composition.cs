using ErpPos.SharedKernel;

namespace ErpPos.Inventory.Domain;

/// <summary>A variant dimension of one product (Size, Colour, Flavour…; fixes P11: any attributes).</summary>
public sealed class VariantAttributeDef : Entity
{
    private VariantAttributeDef()
    {
    }

    public VariantAttributeDef(Guid productId, string name, int sort)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ProductId = productId;
        Name = name.Trim();
        Sort = sort;
    }

    public Guid ProductId { get; private set; }

    public string Name { get; set; } = string.Empty;

    public int Sort { get; set; }

    /// <summary>Values, in order, one per line of text (S\nM\nL).</summary>
    public string Values { get; set; } = string.Empty;
}

/// <summary>
/// One combination of attribute values (e.g. "Large / Red"), with its own code, stock and
/// optionally its own price and cost.
/// </summary>
public sealed class Variant : Entity
{
    private Variant()
    {
    }

    public Variant(Guid productId, string code, string label)
    {
        ProductId = productId;
        Code = code;
        Label = label;
        IsActive = true;
    }

    public Guid ProductId { get; private set; }

    public string Code { get; set; } = string.Empty;

    /// <summary>The attribute values, e.g. "Large / Red" (also the key used to keep variants when attributes change).</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>Null = the product's price.</summary>
    public decimal? SalePrice { get; set; }

    public decimal? CostPrice { get; set; }

    public bool IsActive { get; set; }

    public int Sort { get; set; }
}

/// <summary>A group of choices on a product (e.g. "Doneness", "Extras"), with how many may / must be chosen.</summary>
public sealed class OptionGroup : Entity
{
    private OptionGroup()
    {
    }

    public OptionGroup(Guid productId, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ProductId = productId;
        Name = name.Trim();
    }

    public Guid ProductId { get; private set; }

    public string Name { get; set; } = string.Empty;

    public bool Required { get; set; }

    public int MinChoices { get; set; }

    /// <summary>0 = no limit.</summary>
    public int MaxChoices { get; set; }

    public int Sort { get; set; }
}

/// <summary>A choice in an option group: another product (with quantity) and an extra price.</summary>
public sealed class OptionChoice : Entity
{
    private OptionChoice()
    {
    }

    public OptionChoice(Guid groupId, Guid optionProductId, decimal qty, Guid unitId)
    {
        GroupId = groupId;
        OptionProductId = optionProductId;
        Qty = qty;
        UnitId = unitId;
    }

    public Guid GroupId { get; private set; }

    public Guid OptionProductId { get; set; }

    public Guid OptionVariantId { get; set; }

    /// <summary>Quantity of the option product per unit of the parent.</summary>
    public decimal Qty { get; set; }

    public Guid UnitId { get; set; }

    /// <summary>Added to the parent's price; null = the option product's own price.</summary>
    public decimal? Price { get; set; }

    public int Sort { get; set; }
}

/// <summary>A component of a kit: selling one kit takes these from stock.</summary>
public sealed class KitComponent : Entity
{
    private KitComponent()
    {
    }

    public KitComponent(Guid kitProductId, Guid componentProductId, decimal qty, Guid unitId)
    {
        KitProductId = kitProductId;
        ComponentProductId = componentProductId;
        Qty = qty;
        UnitId = unitId;
    }

    public Guid KitProductId { get; private set; }

    public Guid ComponentProductId { get; set; }

    public Guid ComponentVariantId { get; set; }

    public decimal Qty { get; set; }

    public Guid UnitId { get; set; }

    public int Sort { get; set; }
}

public enum RecipeStatus
{
    Draft = 0,

    /// <summary>The one recipe used for sales and production (one approved per product / variant).</summary>
    Approved = 1,

    Retired = 2,
}

/// <summary>
/// The one recipe model shared with Kitchen (fixes P16): versions, approval, yield and losses.
/// A dish's stock comes from its approved recipe.
/// </summary>
public sealed class Recipe : Entity
{
    private Recipe()
    {
    }

    public Recipe(Guid productId, Guid variantId, int version, decimal yieldQty, Guid yieldUnitId)
    {
        ProductId = productId;
        VariantId = variantId;
        RecipeVersion = version;
        YieldQty = yieldQty;
        YieldUnitId = yieldUnitId;
    }

    public Guid ProductId { get; private set; }

    /// <summary><see cref="Guid.Empty"/> = for every variant without its own recipe.</summary>
    public Guid VariantId { get; private set; }

    public int RecipeVersion { get; private set; }

    public RecipeStatus Status { get; set; }

    /// <summary>How much one batch of this recipe makes (e.g. 10 portions, 2 kg).</summary>
    public decimal YieldQty { get; set; }

    public Guid YieldUnitId { get; set; }

    public string? Note { get; set; }

    public Guid? ApprovedBy { get; set; }

    public DateTime? ApprovedAtUtc { get; set; }
}

public sealed class RecipeLine : Entity
{
    private RecipeLine()
    {
    }

    public RecipeLine(Guid recipeId, Guid ingredientProductId, decimal qty, Guid unitId)
    {
        RecipeId = recipeId;
        IngredientProductId = ingredientProductId;
        Qty = qty;
        UnitId = unitId;
    }

    public Guid RecipeId { get; private set; }

    public Guid IngredientProductId { get; set; }

    public Guid IngredientVariantId { get; set; }

    /// <summary>Quantity for the whole yield.</summary>
    public decimal Qty { get; set; }

    public Guid UnitId { get; set; }

    /// <summary>Trim / cooking loss in % (the stock used is qty × (1 + loss %)).</summary>
    public decimal LossPct { get; set; }

    public int Sort { get; set; }
}

/// <summary>An ingredient that can replace a recipe line when chosen (e.g. margarine for butter).</summary>
public sealed class RecipeAlternative : Entity
{
    private RecipeAlternative()
    {
    }

    public RecipeAlternative(Guid recipeLineId, Guid alternativeProductId, decimal qty, Guid unitId)
    {
        RecipeLineId = recipeLineId;
        AlternativeProductId = alternativeProductId;
        Qty = qty;
        UnitId = unitId;
    }

    public Guid RecipeLineId { get; private set; }

    public Guid AlternativeProductId { get; set; }

    public decimal Qty { get; set; }

    public Guid UnitId { get; set; }

    public int Sort { get; set; }
}
