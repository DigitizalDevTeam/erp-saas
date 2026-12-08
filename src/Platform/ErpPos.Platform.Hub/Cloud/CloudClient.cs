using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ErpPos.Platform.Hub.Cloud;

/// <summary>A call to ERP SaaS failed: no internet / server down (transient) or refused (auth, revoked).</summary>
public sealed class CloudException(string message, bool unauthorized = false, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The token was refused (revoked or replaced in ERP SaaS): pair again.</summary>
    public bool Unauthorized { get; } = unauthorized;

    /// <summary>ERP SaaS error code, e.g. auth.failed or pair.forbidden.</summary>
    public string? ErrorCode { get; init; }
}

/// <summary>HTTP calls to ERP SaaS api/pos-sync/v1.</summary>
public sealed class CloudClient(HttpClient http)
{
    private const string Prefix = "api/pos-sync/v1/";

    public static string NormalizeBaseUrl(string baseUrl)
    {
        var url = baseUrl.Trim().TrimEnd('/');
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url;
        }

        return url + "/";
    }

    public Task<JsonElement> PairAsync(string baseUrl, string code, string machineName, string appVersion, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, baseUrl, null, "hubs/pair", new { code, machine_name = machineName, app_version = appVersion }, ct);

    /// <summary>First connection with the owner's ERP SaaS e-mail and password instead of a pairing code.</summary>
    public Task<JsonElement> PairLoginAsync(string baseUrl, string email, string password, string machineName, string appVersion, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, baseUrl, null, "hubs/pair-login", new { email, password, machine_name = machineName, app_version = appVersion }, ct);

    public Task<JsonElement> HeartbeatAsync(string baseUrl, string token, object body, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, baseUrl, token, "hubs/heartbeat", body, ct);

    public Task<JsonElement> BootstrapAsync(string baseUrl, string token, string entity, long afterId, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, baseUrl, token, $"bootstrap?entity={Uri.EscapeDataString(entity)}&after_id={afterId}&per_page=500", null, ct);

    public Task<JsonElement> ChangesAsync(string baseUrl, string token, string entity, string cursor, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, baseUrl, token, $"changes?entity={Uri.EscapeDataString(entity)}&cursor={Uri.EscapeDataString(cursor)}&per_page=500", null, ct);

    public Task<JsonElement> IdsAsync(string baseUrl, string token, string entity, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, baseUrl, token, $"ids?entity={Uri.EscapeDataString(entity)}", null, ct);

    /// <summary>Sales and other changes made here (P4): result per event — applied / duplicate / rejected.</summary>
    public Task<JsonElement> PushAsync(string baseUrl, string token, IReadOnlyList<object> events, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, baseUrl, token, "push", new { events }, ct);

    public Task<JsonElement> StockAsync(string baseUrl, string token, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, baseUrl, token, "stock", null, ct);

    private async Task<JsonElement> SendAsync(HttpMethod method, string baseUrl, string? token, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri(new Uri(NormalizeBaseUrl(baseUrl)), Prefix + path));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException e) when (e.InnerException is System.Security.Authentication.AuthenticationException)
        {
            // Self-signed / untrusted HTTPS certificate (e.g. a local test server): never accepted.
            throw new CloudException("The ERP SaaS HTTPS certificate is not trusted on this PC. Use the address with a valid certificate (or http:// for a local test server).", inner: e)
            {
                ErrorCode = "cloud.certificate",
            };
        }
        catch (HttpRequestException e)
        {
            throw new CloudException("ERP SaaS can't be reached (no internet?).", inner: e) { ErrorCode = "cloud.unreachable" };
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new CloudException("ERP SaaS did not answer in time.", inner: e);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JsonElement json;
            try
            {
                json = string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
            }
            catch (JsonException e)
            {
                throw new CloudException($"ERP SaaS answered {(int)response.StatusCode} with something that is not the sync API — check the address.", inner: e);
            }

            if (response.IsSuccessStatusCode)
            {
                return json;
            }

            var message = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                ? m.GetString()!
                : $"ERP SaaS refused the request ({(int)response.StatusCode}).";
            var code = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("error", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            throw new CloudException(message, unauthorized: response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) { ErrorCode = code };
        }
    }
}
