using ErpPos.Identity.Application;
using ErpPos.SharedKernel;

namespace ErpPos.Identity.Tests;

public class PairingCodeTests
{
    private sealed class TestClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 25, 10, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public void CodeIsSixDigitsAndWorksOnce()
    {
        var store = new PairingCodeStore(new TestClock());
        var (code, _) = store.Create();

        Assert.Matches("^[0-9]{6}$", code);
        Assert.Null(store.TryConsume(code));
        Assert.Equal("pair.invalid_code", store.TryConsume(code));
    }

    [Fact]
    public void CodeAcceptsSpacesAsShownOnTheCard()
    {
        var store = new PairingCodeStore(new TestClock());
        var (code, _) = store.Create();
        Assert.Null(store.TryConsume($"{code[..3]} {code[3..]}"));
    }

    [Fact]
    public void CodeExpiresAfterTenMinutes()
    {
        var clock = new TestClock();
        var store = new PairingCodeStore(clock);
        var (code, _) = store.Create();
        clock.UtcNow = clock.UtcNow.AddMinutes(10).AddSeconds(1);
        Assert.Equal("pair.invalid_code", store.TryConsume(code));
    }

    [Fact]
    public void WrongCodesBlockPairingForFiveMinutes()
    {
        var clock = new TestClock();
        var store = new PairingCodeStore(clock);
        var (good, _) = store.Create();
        var wrong = good == "111111" ? "222222" : "111111";

        for (var i = 0; i < PairingCodeStore.MaxWrongAttempts - 1; i++)
        {
            Assert.Equal("pair.invalid_code", store.TryConsume(wrong));
        }

        Assert.Equal("pair.blocked", store.TryConsume(wrong));
        Assert.Equal("pair.blocked", store.TryConsume(good)); // even the right code waits

        clock.UtcNow = clock.UtcNow.AddMinutes(5).AddSeconds(1);
        Assert.Null(store.TryConsume(good));
    }
}
