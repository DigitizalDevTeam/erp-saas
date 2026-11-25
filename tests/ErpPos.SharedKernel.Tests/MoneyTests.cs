using ErpPos.SharedKernel;

namespace ErpPos.SharedKernel.Tests;

public class MoneyTests
{
    [Fact]
    public void AddsSameCurrency()
    {
        var total = new Money(10.50m, "MZN") + new Money(4.25m, "MZN");
        Assert.Equal(new Money(14.75m, "MZN"), total);
    }

    [Fact]
    public void RefusesMixedCurrencies()
    {
        Assert.Throws<InvalidOperationException>(() => new Money(1m, "MZN") + new Money(1m, "USD"));
    }

    [Fact]
    public void RoundsHalfAwayFromZero()
    {
        Assert.Equal(2.35m, new Money(2.345m, "MZN").Round().Amount);
        Assert.Equal(-2.35m, new Money(-2.345m, "MZN").Round().Amount);
    }

    [Fact]
    public void QuantityKeepsFractionalUnits()
    {
        var kg = Guid.NewGuid();
        var left = new Quantity(0.5m, kg) - new Quantity(0.15m, kg);
        Assert.Equal(0.35m, left.Value); // erp-saas floored this to 0 (spec P18)
    }

    [Fact]
    public void IdsAreTimeOrdered()
    {
        var first = Ids.New(DateTimeOffset.UtcNow);
        var second = Ids.New(DateTimeOffset.UtcNow.AddMilliseconds(5));
        Assert.True(string.CompareOrdinal(first.ToString(), second.ToString()) < 0);
    }
}
