using ErpPos.SharedKernel;

namespace ErpPos.Identity.Domain;

/// <summary>PIN rules: 4–6 digits, not trivial (all the same digit, or a straight run like 1234 / 6543).</summary>
public static class PinPolicy
{
    public const int MinLength = 4;
    public const int MaxLength = 6;

    public static Result Validate(string? pin)
    {
        if (string.IsNullOrEmpty(pin) || pin.Length < MinLength || pin.Length > MaxLength || !pin.All(char.IsAsciiDigit))
        {
            return Result.Failure("pin.format", $"The PIN must be {MinLength} to {MaxLength} digits.");
        }

        if (pin.Distinct().Count() == 1 || IsRun(pin, +1) || IsRun(pin, -1))
        {
            return Result.Failure("pin.trivial", "This PIN is too easy to guess. Choose another one.");
        }

        return Result.Success();
    }

    private static bool IsRun(string pin, int step)
    {
        for (var i = 1; i < pin.Length; i++)
        {
            if (pin[i] - pin[i - 1] != step)
            {
                return false;
            }
        }

        return true;
    }
}
