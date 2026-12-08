namespace ErpPos.Platform.Contracts;

/// <summary>The Server PC's link to ERP SaaS (POS-LAN-PLAN §5A step 1).</summary>
public static class CloudRoutes
{
    public const string Status = "/api/v1/cloud/status";
    public const string Pair = "/api/v1/cloud/pair";
    public const string SyncNow = "/api/v1/cloud/sync";

    /// <summary>Pull catalog: download everything again (products, users, tables, stock…); records are updated in place.</summary>
    public const string PullCatalog = "/api/v1/cloud/pull";

    /// <summary>POS refresh button (any signed-in user): download everything we sync again, wait until done. Nothing local is deleted.</summary>
    public const string Refresh = "/api/v1/cloud/refresh";

    /// <summary>Live topic sent after a sync brought changes from ERP SaaS: reload products, prices, tables.</summary>
    public const string CatalogTopic = "cloud.catalog";
    public const string Unpair = "/api/v1/cloud/unpair";

    /// <summary>Send the quarantined events again (after the cause was fixed in ERP SaaS).</summary>
    public const string RetryQuarantined = "/api/v1/cloud/retry";

    /// <summary>Login screen, first run: connect with the owner's ERP SaaS e-mail and password, then sign in.</summary>
    public const string ConnectLogin = "/api/v1/cloud/connect-login";

    /// <summary>First-run server setup from ERP SaaS (server PC only): company, branch, admin and all data come from the cloud.</summary>
    public const string Setup = "/api/v1/setup/cloud";
}

/// <param name="BaseUrl">ERP SaaS address, e.g. https://erp.example.com</param>
/// <param name="Code">Pairing code from ERP SaaS → POS → LAN servers (8 characters).</param>
public sealed record CloudPairRequest(string BaseUrl, string Code);

public sealed record CloudConnectLoginRequest(string BaseUrl, string Email, string Password);

/// <param name="Email">The company owner's (or a POS manager's) ERP SaaS login; that person becomes this server's first admin.</param>
public sealed record CloudSetupRequest(string BaseUrl, string Email, string Password);

public sealed record CloudBranchDto(long Id, string Name);

/// <param name="Online">The last call to ERP SaaS worked (internet up, not revoked).</param>
/// <param name="Entities">Per entity: rows imported in the last pull and its last error.</param>
public sealed record CloudStatusDto(
    bool Paired,
    string? BaseUrl,
    string? CompanyName,
    IReadOnlyList<CloudBranchDto> Branches,
    DateTime? PairedAtUtc,
    bool Online,
    bool Syncing,
    DateTime? LastPullAtUtc,
    DateTime? LastStockAtUtc,
    string? LastError,
    IReadOnlyList<CloudEntityStatusDto> Entities,
    int Waiting = 0,
    int Quarantined = 0,
    DateTime? OldestWaitingUtc = null,
    IReadOnlyList<CloudOutboxProblemDto>? Problems = null);

/// <summary>A sale (or other change) not in ERP SaaS: waiting with a reason, or refused (quarantined).</summary>
public sealed record CloudOutboxProblemDto(Guid EventId, string Type, Guid AggregateId, DateTime CreatedAtUtc, bool Quarantined, string? Error);

public sealed record CloudEntityStatusDto(string Entity, bool Bootstrapped, DateTime? LastPullAtUtc, int Rows, string? LastError);

public sealed record CloudResult(bool Success, string? ErrorCode, string? ErrorMessage);
