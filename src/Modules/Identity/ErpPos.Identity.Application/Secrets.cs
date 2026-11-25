using System.Security.Cryptography;
using ErpPos.Identity.Domain;
using Microsoft.AspNetCore.Identity;

namespace ErpPos.Identity.Application;

/// <summary>Hashes PINs and recovery keys (PBKDF2 with salt, from ASP.NET Core Identity).</summary>
public sealed class SecretHasher
{
    private readonly PasswordHasher<User> _hasher = new();

    public string Hash(string secret) => _hasher.HashPassword(null!, secret);

    public bool Verify(string hash, string secret) =>
        _hasher.VerifyHashedPassword(null!, hash, secret) != PasswordVerificationResult.Failed;
}

/// <summary>Creates admin recovery keys: 24 characters in 6 groups, without look-alike letters.</summary>
public static class RecoveryKeyGenerator
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no I, O, 0, 1

    public static string Create()
    {
        Span<char> chars = stackalloc char[24];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        var raw = new string(chars);
        return string.Join('-', Enumerable.Range(0, 6).Select(g => raw.Substring(g * 4, 4)));
    }

    /// <summary>Accepts the key typed with or without dashes / spaces, any case.</summary>
    public static string Normalize(string typed) =>
        new string(typed.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
}
