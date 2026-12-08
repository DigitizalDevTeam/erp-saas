using System.Security.Cryptography;
using ErpPos.Identity.Domain;
using Microsoft.AspNetCore.Identity;

namespace ErpPos.Identity.Application;

/// <summary>Hashes PINs and recovery keys (PBKDF2 with salt, from ASP.NET Core Identity).</summary>
public sealed class SecretHasher
{
    private readonly PasswordHasher<User> _hasher = new();

    public string Hash(string secret) => _hasher.HashPassword(null!, secret);

    public bool Verify(string hash, string secret)
    {
        if (string.IsNullOrEmpty(hash))
        {
            return false;
        }

        // PINs and passwords synced from ERP SaaS are bcrypt ($2y$ from PHP); local ones are PBKDF2.
        if (IsBcrypt(hash))
        {
            try
            {
                return BCrypt.Net.BCrypt.Verify(secret, hash);
            }
            catch (BCrypt.Net.SaltParseException)
            {
                return false;
            }
        }

        return _hasher.VerifyHashedPassword(null!, hash, secret) != PasswordVerificationResult.Failed;
    }

    public static bool IsBcrypt(string hash) =>
        hash.Length == 60 && hash[0] == '$' && hash[1] == '2' && hash[3] == '$';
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
