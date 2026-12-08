using ErpPos.Identity.Application;
using ErpPos.Identity.Domain;

namespace ErpPos.Identity.Tests;

public class PinPolicyTests
{
    [Theory]
    [InlineData("2580")]
    [InlineData("13579")]
    [InlineData("482913")]
    public void AcceptsGoodPins(string pin) => Assert.True(PinPolicy.Validate(pin).IsSuccess);

    [Theory]
    [InlineData(null, "pin.format")]
    [InlineData("123", "pin.format")]      // too short
    [InlineData("1234567", "pin.format")]  // too long
    [InlineData("12a4", "pin.format")]     // not digits
    [InlineData("0000", "pin.trivial")]
    [InlineData("1234", "pin.trivial")]
    [InlineData("6543", "pin.trivial")]
    public void RejectsBadPins(string? pin, string code) => Assert.Equal(code, PinPolicy.Validate(pin).Error?.Code);
}

public class LockoutTests
{
    private static readonly DateTime Now = new(2026, 11, 25, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void LocksAfterFiveWrongPinsForOneMinute()
    {
        var user = new User("Rosa M", "hash");
        for (var i = 0; i < 4; i++)
        {
            user.RegisterFailedAttempt(Now);
        }

        Assert.False(user.IsLocked(Now));
        user.RegisterFailedAttempt(Now);
        Assert.True(user.IsLocked(Now));
        Assert.False(user.IsLocked(Now.AddMinutes(1).AddSeconds(1)));
    }

    [Fact]
    public void RepeatedLockoutsGetLonger()
    {
        var user = new User("Rosa M", "hash");
        for (var i = 0; i < 10; i++)
        {
            user.RegisterFailedAttempt(Now);
        }

        Assert.True(user.IsLocked(Now.AddMinutes(4)));
    }

    [Fact]
    public void SuccessfulLoginClearsFailures()
    {
        var user = new User("Rosa M", "hash");
        user.RegisterFailedAttempt(Now);
        user.RegisterSuccessfulLogin(Now);
        Assert.Equal(0, user.FailedAttempts);
    }

    [Fact]
    public void InitialsFromName()
    {
        Assert.Equal("JS", new User("João Silva", "h").Initials);
        Assert.Equal("AN", new User("Ana", "h").Initials);
    }
}

public class SecretTests
{
    [Fact]
    public void PinIsHashedAndVerifies()
    {
        var hasher = new SecretHasher();
        var hash = hasher.Hash("2580");
        Assert.DoesNotContain("2580", hash, StringComparison.Ordinal);
        Assert.True(hasher.Verify(hash, "2580"));
        Assert.False(hasher.Verify(hash, "2581"));
    }

    [Fact]
    public void RecoveryKeyFormatAndNormalize()
    {
        var key = RecoveryKeyGenerator.Create();
        Assert.Matches("^[A-Z2-9]{4}(-[A-Z2-9]{4}){5}$", key);
        Assert.Equal(key.Replace("-", "", StringComparison.Ordinal),
            RecoveryKeyGenerator.Normalize(key.ToLowerInvariant().Replace('-', ' ')));
    }
}

public class CloudHashTests
{
    [Fact]
    public void PinsSyncedFromErpSaasAreCheckedAgainstTheirBcryptHash()
    {
        var hasher = new SecretHasher();
        const string phpHash = "$2y$10$GY1uPYQBJ.OflqZ4qzFeIuUthk5K6VKhpvLM95Sek0kf1TSOPFEYa"; // password_hash("4321")

        Assert.True(hasher.Verify(phpHash, "4321"));
        Assert.False(hasher.Verify(phpHash, "1234"));
        Assert.False(hasher.Verify(string.Empty, "4321"));

        // Local PINs keep working (PBKDF2).
        Assert.True(hasher.Verify(hasher.Hash("2580"), "2580"));
    }
}
