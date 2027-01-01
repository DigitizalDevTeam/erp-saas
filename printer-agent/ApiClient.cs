using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PosPrinterAgent;

public sealed class ApiClient
{
    /// <summary>The agent version (from &lt;Version&gt; in the csproj), e.g. "1.3.0".</summary>
    public static readonly string AgentVersion =
        typeof(ApiClient).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    // One HttpClient for the whole process: a new one per 2-second poll leaks sockets
    // (TIME_WAIT) and repeats the TLS handshake on every poll.
    private static readonly HttpClient Http = CreateHttp();

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private static HttpClient CreateHttp()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5), // pick up DNS changes
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PosPrinterAgent/" + AgentVersion);
        http.DefaultRequestHeaders.Add("X-Agent-Version", AgentVersion);
        return http;
    }

    private readonly HttpClient _http = Http;
    private readonly JsonSerializerOptions _json = Json;

    public ApiClient(AgentConfig config)
    {
        BaseApi = config.ApiRoot();
        BranchId = config.BranchId;
    }

    public string BaseApi { get; }
    public int BranchId { get; set; }

    public static async Task<List<BranchDto>> FetchBranchesAsync(string baseUrl, CancellationToken ct)
    {
        var cfg = new AgentConfig { BaseUrl = baseUrl };
        var url = cfg.ApiRoot() + "/printer-agent/branches";
        using var res = await Http.GetAsync(url, ct);
        await EnsureSuccess(res);
        var body = await res.Content.ReadFromJsonAsync<ApiEnvelope<BranchesData>>(Json, ct);
        return body?.Data?.Branches ?? new List<BranchDto>();
    }

    public async Task<HeartbeatInfo> HeartbeatAsync(CancellationToken ct)
    {
        var payload = new
        {
            branch_id = BranchId,
            machine_name = Environment.MachineName,
        };
        using var res = await _http.PostAsJsonAsync($"{BaseApi}/printer-agent/heartbeat", payload, ct);
        await EnsureSuccess(res);
        var body = await res.Content.ReadFromJsonAsync<ApiEnvelope<HeartbeatInfo>>(_json, ct);
        return body?.Data ?? new HeartbeatInfo();
    }

    /// <summary>
    /// Download the POS logo from Laravel and store it under LocalAppData when the hash changes.
    /// </summary>
    public async Task<bool> DownloadLogoIfChangedAsync(string? logoHash, CancellationToken ct)
    {
        var hash = (logoHash ?? "").Trim();
        if (hash.Length == 0)
        {
            return false;
        }

        if (string.Equals(hash, SlipLogoStore.ReadSavedHash(), StringComparison.OrdinalIgnoreCase)
            && SlipLogoStore.HasSlipLogo())
        {
            return false;
        }

        var url = $"{BaseApi}/printer-agent/logo?branch_id={BranchId}";
        using var res = await _http.GetAsync(url, ct);
        await EnsureSuccess(res);
        var bytes = await res.Content.ReadAsByteArrayAsync(ct);
        SlipLogoStore.SaveSlipLogoFromBytes(bytes);
        SlipLogoStore.WriteSavedHash(hash);
        return true;
    }

    public async Task SyncPrintersAsync(IEnumerable<(string SystemName, string DisplayName)> printers, CancellationToken ct)
    {
        var list = printers.Select(p => new
        {
            system_name = p.SystemName,
            display_name = p.DisplayName,
        }).ToList();

        var payload = new
        {
            branch_id = BranchId,
            machine_name = Environment.MachineName,
            printers = list,
        };
        using var res = await _http.PostAsJsonAsync($"{BaseApi}/printer-agent/printers", payload, ct);
        await EnsureSuccess(res);
    }

    public async Task<List<PrintJobDto>> ClaimJobsAsync(CancellationToken ct)
    {
        var url = $"{BaseApi}/printer-agent/jobs?branch_id={BranchId}&machine_name={Uri.EscapeDataString(Environment.MachineName)}";
        using var res = await _http.GetAsync(url, ct);
        await EnsureSuccess(res);
        var body = await res.Content.ReadFromJsonAsync<ApiEnvelope<JobsData>>(_json, ct);
        return body?.Data?.Jobs ?? new List<PrintJobDto>();
    }

    public async Task AckAsync(long jobId, bool success, string? error, CancellationToken ct)
    {
        var payload = new
        {
            status = success ? "done" : "failed",
            error_message = error,
            branch_id = BranchId,
        };
        using var res = await _http.PostAsJsonAsync($"{BaseApi}/printer-agent/jobs/{jobId}/ack", payload, ct);
        await EnsureSuccess(res);
    }

    private static async Task EnsureSuccess(HttpResponseMessage res)
    {
        if (res.IsSuccessStatusCode)
        {
            return;
        }

        var text = await res.Content.ReadAsStringAsync();
        if (text.Length > 300)
        {
            text = text[..300] + "…";
        }

        throw new HttpRequestException($"HTTP {(int)res.StatusCode}: {text}", null, res.StatusCode);
    }
}

public sealed class ApiEnvelope<T>
{
    [JsonPropertyName("is_success")]
    public bool IsSuccess { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    [JsonPropertyName("data")]
    public T? Data { get; set; }
}

public sealed class BranchesData
{
    [JsonPropertyName("branches")]
    public List<BranchDto> Branches { get; set; } = new();
}

public sealed class BranchDto
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? $"#{Id}" : Name!;
}

public sealed class HeartbeatInfo
{
    [JsonPropertyName("invoice_template")]
    public string? InvoiceTemplate { get; set; }

    [JsonPropertyName("logo_hash")]
    public string? LogoHash { get; set; }

    /// <summary>Newer agent offered by the ERP (null when none / older ERP).</summary>
    [JsonPropertyName("update")]
    public AgentUpdateInfo? Update { get; set; }
}

public sealed class JobsData
{
    [JsonPropertyName("jobs")]
    public List<PrintJobDto> Jobs { get; set; } = new();
}

public sealed class PrintJobDto
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("zone")]
    public string? Zone { get; set; }

    [JsonPropertyName("system_printer_name")]
    public string? SystemPrinterName { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("payload")]
    public JsonElement Payload { get; set; }

    [JsonPropertyName("pos_id")]
    public long? PosId { get; set; }

    [JsonPropertyName("status")]
    public string? Status { get; set; }
}
