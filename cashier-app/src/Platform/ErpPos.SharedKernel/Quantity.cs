namespace ErpPos.SharedKernel;

/// <summary>
/// A stock quantity in a unit. Stored as DECIMAL(19,6), so fractional units
/// (0.25 kg, 0.5 L) are exact — erp-saas lost these by rounding down (spec P18).
/// </summary>
public readonly record struct Quantity(decimal Value, Guid UnitId)
{
    public const int StoragePrecision = 6;

    public static Quantity operator +(Quantity left, Quantity right)
    {
        EnsureSameUnit(left, right);
        return left with { Value = left.Value + right.Value };
    }

    public static Quantity operator -(Quantity left, Quantity right)
    {
        EnsureSameUnit(left, right);
        return left with { Value = left.Value - right.Value };
    }

    public static Quantity Add(Quantity left, Quantity right) => left + right;

    public static Quantity Subtract(Quantity left, Quantity right) => left - right;

    public bool IsNegative => Value < 0m;

    private static void EnsureSameUnit(Quantity left, Quantity right)
    {
        if (left.UnitId != right.UnitId)
        {
            throw new InvalidOperationException("Convert quantities to the same unit first.");
        }
    }
}
