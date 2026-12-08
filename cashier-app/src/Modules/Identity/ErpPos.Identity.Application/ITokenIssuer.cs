namespace ErpPos.Identity.Application;

/// <summary>Issues the session token after a successful PIN login (implemented by the Hub with JWT).</summary>
public interface ITokenIssuer
{
    (string Token, DateTimeOffset ExpiresAtUtc) Issue(Guid userId, string displayName, IReadOnlyList<string> roles);
}
