using System.Globalization;

namespace ErpPos.SharedKernel;

/// <summary>
/// An amount in a currency. Stored as DECIMAL(19,4) (PLAN §3.0).
/// Arithmetic only between equal currencies; rounding is explicit.
/// </summary>
public readonly record struct Money(decimal Amount, string Currency)
{
    public const int StoragePrecision = 4;

    public static Money Zero(string currency) => new(0m, currency);

    public Money Round(int decimals = 2) =>
        this with { Amount = decimal.Round(Amount, decimals, MidpointRounding.AwayFromZero) };

    public static Money operator +(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return left with { Amount = left.Amount + right.Amount };
    }

    public static Money operator -(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return left with { Amount = left.Amount - right.Amount };
    }

    public static Money operator *(Money money, decimal factor) =>
        money with { Amount = money.Amount * factor };

    public static Money operator -(Money money) => money with { Amount = -money.Amount };

    public static Money Add(Money left, Money right) => left + right;

    public static Money Subtract(Money left, Money right) => left - right;

    public static Money Multiply(Money money, decimal factor) => money * factor;

    public static Money Negate(Money money) => -money;

    public bool IsZero => Amount == 0m;

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Amount:0.00##} {Currency}");

    private static void EnsureSameCurrency(Money left, Money right)
    {
        if (!string.Equals(left.Currency, right.Currency, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Cannot combine {left.Currency} and {right.Currency} amounts.");
        }
    }
}
