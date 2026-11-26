using System.Security.Cryptography;
using ErpPos.SharedKernel;

namespace ErpPos.Identity.Application;

/// <summary>
/// One-time pairing codes, kept in memory on the server only (a restart just means "make a new code").
/// 6 digits, valid 10 minutes, single use. Wrong guesses are rate-limited: after
/// <see cref="MaxWrongAttempts"/> wrong codes, pairing is blocked for <see cref="BlockDuration"/>
/// so a 6-digit code can't be brute-forced (AUDIT G8).
/// </summary>
public sealed class PairingCodeStore(IClock clock)
{
    public static readonly TimeSpan Validity = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan BlockDuration = TimeSpan.FromMinutes(5);
    public const int MaxWrongAttempts = 5;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _codes = [];
    private int _wrongAttempts;
    private DateTimeOffset? _blockedUntil;

    public (string Code, DateTimeOffset ExpiresAtUtc) Create()
    {
        lock (_gate)
        {
            RemoveExpired();
            string code;
            do
            {
                code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
            }
            while (_codes.ContainsKey(code));

            var expires = clock.UtcNow.Add(Validity);
            _codes[code] = expires;
            return (code, expires);
        }
    }

    /// <summary>Checks and consumes a code. Returns an error code, or null when accepted.</summary>
    public string? TryConsume(string? code)
    {
        lock (_gate)
        {
            var now = clock.UtcNow;
            if (_blockedUntil is { } until && until > now)
            {
                return "pair.blocked";
            }

            RemoveExpired();
            var normalized = new string((code ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
            if (_codes.Remove(normalized))
            {
                _wrongAttempts = 0;
                return null;
            }

            if (++_wrongAttempts >= MaxWrongAttempts)
            {
                _blockedUntil = now.Add(BlockDuration);
                _wrongAttempts = 0;
                return "pair.blocked";
            }

            return "pair.invalid_code";
        }
    }

    /// <summary>
    /// Uses up the active code for which <paramref name="matches"/> is true (the PC sends a proof
    /// made from the code, not the code). Wrong proofs count like wrong codes (brute-force block).
    /// </summary>
    public string? TryConsumeMatching(Func<string, bool> matches)
    {
        ArgumentNullException.ThrowIfNull(matches);
        lock (_gate)
        {
            var now = clock.UtcNow;
            if (_blockedUntil is { } until && until > now)
            {
                return "pair.blocked";
            }

            RemoveExpired();
            var code = _codes.Keys.FirstOrDefault(matches);
            if (code is not null && _codes.Remove(code))
            {
                _wrongAttempts = 0;
                return null;
            }

            if (++_wrongAttempts >= MaxWrongAttempts)
            {
                _blockedUntil = now.Add(BlockDuration);
                _wrongAttempts = 0;
                return "pair.blocked";
            }

            return "pair.invalid_code";
        }
    }

    private void RemoveExpired()
    {
        var now = clock.UtcNow;
        foreach (var expired in _codes.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList())
        {
            _codes.Remove(expired);
        }
    }
}
