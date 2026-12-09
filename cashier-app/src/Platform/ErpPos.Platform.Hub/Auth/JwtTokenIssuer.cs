using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using ErpPos.Identity.Application;
using Microsoft.IdentityModel.Tokens;

namespace ErpPos.Platform.Hub.Auth;

/// <summary>
/// Signs session tokens with a key created once per server (kept in the hub data folder).
/// Tokens last one working day; switching user or idle lock simply drops the token on the PC.
/// </summary>
public sealed class JwtTokenIssuer(JwtKey key) : ITokenIssuer
{
    public const string Issuer = "erppos-hub";
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(14);

    public (string Token, DateTimeOffset ExpiresAtUtc) Issue(Guid userId, string displayName, IReadOnlyList<string> roles)
    {
        var expires = DateTimeOffset.UtcNow.Add(Lifetime);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(ClaimTypes.Name, displayName),
        };
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));

        var token = new JwtSecurityToken(
            Issuer, Issuer, claims, expires: expires.UtcDateTime,
            signingCredentials: new SigningCredentials(key.SecurityKey, SecurityAlgorithms.HmacSha256));
        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }
}

/// <summary>The server's token-signing key (256-bit), created on first start.</summary>
public sealed class JwtKey
{
    private JwtKey(byte[] bytes) => SecurityKey = new SymmetricSecurityKey(bytes);

    public SymmetricSecurityKey SecurityKey { get; }

    public static JwtKey LoadOrCreate(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        var path = Path.Combine(dataDirectory, "token.key");
        if (!File.Exists(path))
        {
            File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(32));
        }

        return new JwtKey(File.ReadAllBytes(path));
    }
}
