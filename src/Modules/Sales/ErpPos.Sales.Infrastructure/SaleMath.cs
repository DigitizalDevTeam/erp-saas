namespace ErpPos.Sales.Infrastructure;

/// <summary>
/// Line and tax arithmetic for POS documents. Amounts are rounded to 2 decimals (MZN); with
/// tax-inclusive prices the rounding difference goes to the last tax, so the line total always
/// equals the price the customer saw.
/// </summary>
public static class SaleMath
{
    public sealed record TaxRate(Guid TaxCodeId, string Code, decimal RatePercent);

    public sealed record LineTax(Guid TaxCodeId, string Code, decimal RatePercent, decimal BaseAmount, decimal TaxAmount);

    /// <param name="Gross">Qty × unit price (on the price's own tax basis).</param>
    /// <param name="Discount">All discount on the line (line + share of the cart), same basis as the price.</param>
    public sealed record LineAmounts(decimal Gross, decimal Discount, decimal Net, decimal Tax, decimal Total, IReadOnlyList<LineTax> Taxes);

    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static LineAmounts Line(decimal qty, decimal unitPrice, decimal discount, bool priceIncludesTax, IReadOnlyList<TaxRate> taxes)
    {
        ArgumentNullException.ThrowIfNull(taxes);
        var gross = Round(qty * unitPrice);
        var after = gross - discount;
        var rate = taxes.Sum(t => t.RatePercent) / 100m;
        var net = priceIncludesTax ? Round(after / (1 + rate)) : Round(after);
        var lineTaxes = taxes.Select(t => new LineTax(t.TaxCodeId, t.Code, t.RatePercent, net, Round(net * t.RatePercent / 100m))).ToList();
        var tax = lineTaxes.Sum(t => t.TaxAmount);
        if (priceIncludesTax && lineTaxes.Count > 0)
        {
            var difference = after - net - tax;
            if (difference != 0)
            {
                var last = lineTaxes[^1];
                lineTaxes[^1] = last with { TaxAmount = last.TaxAmount + difference };
                tax += difference;
            }
        }

        return new LineAmounts(gross, discount, net, tax, net + tax, lineTaxes);
    }

    /// <summary>Spreads an amount over lines in proportion to their weights; the rounding rest goes to the largest line.</summary>
    public static IReadOnlyList<decimal> Spread(decimal amount, IReadOnlyList<decimal> weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        var total = weights.Sum();
        if (amount == 0 || total <= 0)
        {
            return weights.Select(_ => 0m).ToList();
        }

        var parts = weights.Select(w => Round(amount * w / total)).ToList();
        var rest = amount - parts.Sum();
        if (rest != 0)
        {
            var largest = weights.Select((w, i) => (w, i)).MaxBy(x => x.w).i;
            parts[largest] += rest;
        }

        return parts;
    }
}
