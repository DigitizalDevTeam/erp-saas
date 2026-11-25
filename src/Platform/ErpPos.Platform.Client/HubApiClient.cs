using System.Net.Http.Json;
using ErpPos.Platform.Contracts;

namespace ErpPos.Platform.Client;

/// <summary>Typed client for the Hub API. Every screen talks to the server through clients like this.</summary>
public sealed class HubApiClient(HttpClient http)
{
    /// <summary>Checks a server typed in by hand ("Enter IP manually").</summary>
    public async Task<ServerInfo?> GetServerInfoAsync(Uri baseUri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        try
        {
            return await http.GetFromJsonAsync<ServerInfo>(
                new Uri(baseUri, ApiRoutes.ServerInfo), JsonOptions.Web, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return null; // not reachable or not an ERPPOS server
        }
    }
}
