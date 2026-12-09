namespace ErpPos.Platform.Documents;

/// <summary>
/// The language a document is printed in for the current request: the language selected on the PC
/// that asks for it (sent as Accept-Language), so a user working in English gets English prints.
/// When a request names none (background jobs, emails), the company document language is used.
/// </summary>
public sealed class DocumentLanguage
{
    /// <summary>"en" or "pt", or null when the request didn't say.</summary>
    public string? Requested { get; private set; }

    /// <summary>Takes the first language of an Accept-Language header; only English and Portuguese are known.</summary>
    public void SetFromHeader(string? acceptLanguage)
    {
        var first = acceptLanguage?.Split(',')[0].Trim();
        Requested = first is { Length: >= 2 } ? first[..2].ToLowerInvariant() switch
        {
            "pt" => "pt",
            "en" => "en",
            _ => null,
        } : null;
    }
}
