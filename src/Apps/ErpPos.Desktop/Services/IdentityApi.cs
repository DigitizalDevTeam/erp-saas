using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ErpPos.Identity.Contracts;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Services;

/// <summary>Setup, pairing and login calls to the Hub. Sends this PC's device key; holds the session token after login.</summary>
public sealed class IdentityApi(HttpClient http, DeviceConfigStore config, ErpPos.Platform.Client.PinnedServer pin) : IDisposable
{
    /// <summary>Backups, restores and large files: minutes instead of the normal 10 seconds (same pinned HTTPS).</summary>
    private readonly HttpClient _longRunning = new(pin.CreateHandler()) { Timeout = TimeSpan.FromMinutes(30) };

    public void Dispose() => _longRunning.Dispose();

    /// <summary>The short security code of the server this PC talks to (compare with the server card).</summary>
    public async Task<string?> GetServerSecurityCodeAsync(CancellationToken ct = default)
    {
        await http.GetFromJsonAsync<ErpPos.Platform.Contracts.ServerInfo>(new Uri(Server, ErpPos.Platform.Contracts.ApiRoutes.ServerInfo), ct).ConfigureAwait(false);
        return pin.LastSeenFingerprint is { } fp ? ErpPos.Platform.Contracts.ServerTrust.ShortCode(fp) : null;
    }

    public string? Token { get; private set; }

    public LoginResult? Session { get; private set; }

    /// <summary>Raised after a login or a logout (switch user, idle lock): windows tied to a user close.</summary>
    public event EventHandler? SessionChanged;

    public bool IsAdmin { get; private set; }

    private Uri Server => config.Current.ServerUri
        ?? throw new InvalidOperationException("No server selected.");

    public async Task<SetupStatus?> GetSetupStatusAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<SetupStatus>(new Uri(Server, IdentityRoutes.SetupStatus), ct).ConfigureAwait(false);

    public async Task<SetupResult> RunSetupAsync(SetupRequest request, CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync(new Uri(Server, IdentityRoutes.Setup), request, ct)
            .ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<SetupResult>(ct).ConfigureAwait(false)
            ?? new SetupResult(false, null, "setup.failed", null);
    }

    /// <summary>First-run setup from ERP SaaS (connect, create, download everything); can take a few minutes.</summary>
    public async Task<SetupResult> RunCloudSetupAsync(Platform.Contracts.CloudSetupRequest request, CancellationToken ct = default)
    {
        using var response = await _longRunning.PostAsJsonAsync(new Uri(Server, Platform.Contracts.CloudRoutes.Setup), request, ct)
            .ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<SetupResult>(ct).ConfigureAwait(false)
            ?? new SetupResult(false, null, "setup.failed", null);
    }

    /// <summary>
    /// Makes sure this PC is paired. The server PC pairs itself; another PC returns false and must
    /// show the pairing screen.
    /// </summary>
    public async Task<bool> EnsurePairedAsync(CancellationToken ct = default)
    {
        if (config.IsPaired && config.GetDeviceKey() is not null)
        {
            return true;
        }

        if (!config.Current.IsServerPc)
        {
            return false;
        }

        using var response = await http.PostAsJsonAsync(
            new Uri(Server, DeviceRoutes.PairLocal),
            new PairLocalRequest(Environment.MachineName, Environment.MachineName), ct).ConfigureAwait(false);
        var result = await response.Content.ReadFromJsonAsync<PairResult>(ct).ConfigureAwait(false);
        if (result is { Success: true, DeviceId: { } id, DeviceKey: { } key })
        {
            // The server PC talks to its own Hub on 127.0.0.1, so the certificate it sees is the real one.
            config.Current.ServerFingerprint ??= pin.LastSeenFingerprint;
            config.SetDevice(id, key);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Pairs with the code shown on the server PC. The code itself is never sent: the PC sends a
    /// proof made from the code and the certificate it sees, then pins that certificate.
    /// </summary>
    public async Task<PairResult> PairAsync(string code, string deviceName, int kind, CancellationToken ct = default)
    {
        // Connect first, so we know which certificate this server shows.
        await http.GetFromJsonAsync<ErpPos.Platform.Contracts.ServerInfo>(new Uri(Server, ErpPos.Platform.Contracts.ApiRoutes.ServerInfo), ct).ConfigureAwait(false);
        if (pin.LastSeenFingerprint is not { } seen)
        {
            return new PairResult(false, null, null, "pair.failed");
        }

        var proof = ErpPos.Platform.Contracts.ServerTrust.PairingProof(code, seen);
        using var response = await http.PostAsJsonAsync(
            new Uri(Server, DeviceRoutes.Pair),
            new PairRequest(string.Empty, deviceName, Environment.MachineName, kind, proof), ct).ConfigureAwait(false);
        var result = await response.Content.ReadFromJsonAsync<PairResult>(ct).ConfigureAwait(false)
            ?? new PairResult(false, null, null, "pair.failed");
        if (result is { Success: true, DeviceId: { } id, DeviceKey: { } key })
        {
            config.Current.ServerFingerprint = seen;
            config.SetDevice(id, key);
        }

        return result;
    }

    public async Task<PairingCodeResult?> CreatePairingCodeAsync(CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Post, DeviceRoutes.PairingCode, null, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<PairingCodeResult>(ct).ConfigureAwait(false)
            : null;
    }

    public async Task<IReadOnlyList<LoginTile>> GetTilesAsync(CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Get, IdentityRoutes.LoginUsers, null, ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<List<LoginTile>>(ct).ConfigureAwait(false) ?? [];
    }

    public async Task<LoginResult> LoginAsync(Guid userId, string pin, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Post, IdentityRoutes.Login, JsonContent.Create(new LoginRequest(userId, pin)), ct)
            .ConfigureAwait(false);
        var result = await response.Content.ReadFromJsonAsync<LoginResult>(ct).ConfigureAwait(false)
            ?? LoginResult.Failed("login.failed");
        if (result.Success)
        {
            Token = result.Token;
            Session = result;
            IsAdmin = result.Roles?.Contains("admin") == true;
            SessionChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    /// <summary>E-mail and password of an ERP SaaS user, checked on the Server PC (works offline).</summary>
    public async Task<LoginResult> PasswordLoginAsync(string email, string password, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Post, IdentityRoutes.PasswordLogin, JsonContent.Create(new PasswordLoginRequest(email, password)), ct)
            .ConfigureAwait(false);
        var result = await response.Content.ReadFromJsonAsync<LoginResult>(ct).ConfigureAwait(false)
            ?? LoginResult.Failed("login.failed");
        if (result.Success)
        {
            Token = result.Token;
            Session = result;
            IsAdmin = result.Roles?.Contains("admin") == true;
            SessionChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    /// <summary>
    /// First run: connect this server to ERP SaaS with the owner's e-mail and password, download everything,
    /// then sign in (can take a few minutes on a big catalogue).
    /// </summary>
    public async Task<LoginResult> ConnectAndLoginAsync(string baseUrl, string email, string password, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Post, Platform.Contracts.CloudRoutes.ConnectLogin,
            JsonContent.Create(new Platform.Contracts.CloudConnectLoginRequest(baseUrl, email, password)), ct, longRunning: true).ConfigureAwait(false);
        var result = await response.Content.ReadFromJsonAsync<LoginResult>(ct).ConfigureAwait(false)
            ?? LoginResult.Failed("login.failed");
        if (result.Success)
        {
            Token = result.Token;
            Session = result;
            IsAdmin = result.Roles?.Contains("admin") == true;
            SessionChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public bool HasRole(string roleCode) => Session?.Roles?.Contains(roleCode) == true;

    /// <summary>The logged-in user's level for a permission (UI only; the server checks again).</summary>
    public PermissionMode PermissionLevel(string code) =>
        Session?.Permissions?.GetValueOrDefault(code, PermissionMode.None) ?? PermissionMode.None;

    public bool Can(string code) => PermissionLevel(code) == PermissionMode.Direct;

    public Task<List<PermissionDefinition>> GetPermissionCatalogueAsync(CancellationToken ct = default) =>
        GetListAsync<PermissionDefinition>(PermissionRoutes.Catalogue, ct);

    public Task<List<RolePermissionLevel>> GetRolePermissionsAsync(Guid roleId, CancellationToken ct = default) =>
        GetListAsync<RolePermissionLevel>($"/api/v1/roles/{roleId}/permissions", ct);

    public Task<CommandResult> SaveRolePermissionsAsync(Guid roleId, IReadOnlyList<RolePermissionLevel> levels, CancellationToken ct = default) =>
        CommandAsync(HttpMethod.Put, $"/api/v1/roles/{roleId}/permissions", new SaveRolePermissionsRequest(levels), ct);

    public Task<List<ApproverTile>> ListApproversAsync(string actionCode, CancellationToken ct = default) =>
        GetListAsync<ApproverTile>($"{PermissionRoutes.Approvers}?action={Uri.EscapeDataString(actionCode)}", ct);

    public async Task<ApprovalResult> ApproveAsync(ApprovalRequest request, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Post, PermissionRoutes.Approvals, JsonContent.Create(request), ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<ApprovalResult>(ct).ConfigureAwait(false)
            ?? new ApprovalResult(false, null, "approval.failed");
    }

    public async Task<IReadOnlyList<DeviceSummary>> ListDevicesAsync(CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Get, DeviceRoutes.List, null, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<List<DeviceSummary>>(ct).ConfigureAwait(false) ?? []
            : [];
    }

    public async Task<bool> RevokeDeviceAsync(Guid deviceId, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Post, $"{DeviceRoutes.List}/{deviceId}/revoke", null, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    public Task<List<UserSummary>> ListUsersAsync(CancellationToken ct = default) => GetListAsync<UserSummary>(UserRoutes.Users, ct);

    public Task<List<RoleSummary>> ListRolesAsync(CancellationToken ct = default) => GetListAsync<RoleSummary>(UserRoutes.Roles, ct);

    public Task<List<BranchSummary>> ListBranchesAsync(CancellationToken ct = default) =>
        GetListAsync<BranchSummary>(SettingsRoutes.Branches, ct);

    public Task<CommandResult> CreateUserAsync(SaveUserRequest request, CancellationToken ct = default) =>
        CommandAsync(HttpMethod.Post, UserRoutes.Users, request, ct);

    public Task<CommandResult> UpdateUserAsync(Guid id, SaveUserRequest request, CancellationToken ct = default) =>
        CommandAsync(HttpMethod.Put, $"{UserRoutes.Users}/{id}", request, ct);

    public Task<CommandResult> UnlockUserAsync(Guid id, CancellationToken ct = default) =>
        CommandAsync(HttpMethod.Post, $"{UserRoutes.Users}/{id}/unlock", null, ct);

    public Task<CommandResult> SetOwnLanguageAsync(string language, CancellationToken ct = default) =>
        CommandAsync(HttpMethod.Put, UserRoutes.OwnLanguage, new ChangeLanguageRequest(language), ct);

    public Task<CommandResult> ChangeOwnPinAsync(string newPin, CancellationToken ct = default) =>
        CommandAsync(HttpMethod.Post, UserRoutes.ChangeOwnPin, new ChangePinRequest(newPin), ct);

    public async Task<RecoverAdminResult> RecoverAdminAsync(Guid userId, string recoveryKey, string newPin, CancellationToken ct = default)
    {
        using var response = await SendAsync(
            HttpMethod.Post, UserRoutes.RecoverAdmin,
            JsonContent.Create(new RecoverAdminRequest(userId, recoveryKey, newPin)), ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<RecoverAdminResult>(ct).ConfigureAwait(false)
            ?? new RecoverAdminResult(false, null, "recover.failed");
    }

    /// <summary>GET with this PC's device key and the session; null when not found / not allowed.</summary>
    public async Task<T?> GetAsync<T>(string route, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Get, route, null, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<T>(ct).ConfigureAwait(false) : default;
    }

    public async Task<byte[]?> GetBytesAsync(string route, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Get, route, null, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false) : null;
    }

    /// <summary>Long operation with a JSON body (backup, restore): no 10-second limit.</summary>
    public async Task<TResult?> SendJsonLongAsync<TResult>(HttpMethod method, string route, object body, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        using var response = await SendAsync(method, route, JsonContent.Create(body, body.GetType()), ct, longRunning: true).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<TResult>(ct).ConfigureAwait(false) : default;
    }

    /// <summary>Uploads a file as the raw request body (e.g. a backup .zip).</summary>
    public async Task<TResult?> UploadFileAsync<TResult>(string route, string path, string contentType, CancellationToken ct = default)
    {
        await using var file = File.OpenRead(path);
        using var content = new StreamContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var response = await SendAsync(HttpMethod.Post, route, content, ct, longRunning: true).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<TResult>(ct).ConfigureAwait(false) : default;
    }

    /// <summary>Streams a download straight to a file (large backups never sit in memory).</summary>
    public async Task<bool> DownloadToFileAsync(string route, string path, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Get, route, null, ct, longRunning: true).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return false;
        }

        await using var target = File.Create(path);
        await response.Content.CopyToAsync(target, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>POST/PUT a JSON body and read a JSON result (module screens use this).</summary>
    public async Task<TResult?> SendJsonAsync<TResult>(HttpMethod method, string route, object body, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        using var response = await SendAsync(method, route, JsonContent.Create(body, body.GetType()), ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<TResult>(ct).ConfigureAwait(false) : default;
    }

    private async Task<List<T>> GetListAsync<T>(string route, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, route, null, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<List<T>>(ct).ConfigureAwait(false) ?? []
            : [];
    }

    private async Task<CommandResult> CommandAsync(HttpMethod method, string route, object? body, CancellationToken ct)
    {
        using var response = await SendAsync(method, route, body is null ? null : JsonContent.Create(body, body.GetType()), ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return CommandResult.Fail("http." + (int)response.StatusCode, response.ReasonPhrase ?? string.Empty);
        }

        return await response.Content.ReadFromJsonAsync<CommandResult>(ct).ConfigureAwait(false)
            ?? CommandResult.Fail("command.failed", string.Empty);
    }

    /// <summary>The server this PC talks to (for the live connection).</summary>
    public Uri ServerUri => Server;

    /// <summary>This PC's device id and key, for connections that can't go through <see cref="SendAsync"/>.</summary>
    public (string Id, string Key)? DeviceCredentials =>
        config.Current.DeviceId is { } id && config.GetDeviceKey() is { } key ? (id.ToString(), key) : null;

    /// <summary>Switch user / idle lock: forget the session on this PC (LOGIN-POS-SECURITY §3.2).</summary>
    public void Logout()
    {
        Token = null;
        Session = null;
        IsAdmin = false;
        SessionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sends a request with this PC's device key and the session token. 401 "not paired" clears the pairing.</summary>
    /// <summary>
    /// A sensitive action (stock adjustment, void…). Returns <c>ApprovalNeeded</c> when the server
    /// wants a manager approval: ask for one (ApprovalPrompt) and call again with its id.
    /// </summary>
    public async Task<(TResult? Result, bool ApprovalNeeded)> SendActionAsync<TResult>(HttpMethod method, string route, object body, Guid? approvalId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        using var response = await SendAsync(method, route, JsonContent.Create(body, body.GetType()), ct, approvalId: approvalId).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            return (default, true);
        }

        return (response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<TResult>(ct).ConfigureAwait(false) : default, false);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string route, HttpContent? content, CancellationToken ct, bool longRunning = false, Guid? approvalId = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(Server, route)) { Content = content };

        // The language selected on this PC: the Hub prints documents in it.
        request.Headers.AcceptLanguage.Add(new System.Net.Http.Headers.StringWithQualityHeaderValue(
            Localization.LocalizationManager.Instance.Culture.TwoLetterISOLanguageName));
        if (approvalId is { } approval)
        {
            request.Headers.Add("X-Approval-Id", approval.ToString());
        }

        if (config.Current.DeviceId is { } deviceId && config.GetDeviceKey() is { } key)
        {
            request.Headers.Add(DeviceRoutes.DeviceIdHeader, deviceId.ToString());
            request.Headers.Add(DeviceRoutes.DeviceKeyHeader, key);
        }

        if (Token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        }

        var response = await (longRunning ? _longRunning : http).SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized && Token is null)
        {
            // Not logged in yet, so 401 means the device itself was refused (revoked or unknown).
            config.ClearDevice();
            throw new DeviceNotPairedException();
        }

        // PCs paired before HTTPS have no pin yet: the first server that accepts their device key is pinned.
        if (response.IsSuccessStatusCode && config.Current.ServerFingerprint is null && config.IsPaired && pin.LastSeenFingerprint is { } seen)
        {
            config.Current.ServerFingerprint = seen;
            config.Save();
        }

        return response;
    }
}

/// <summary>The server no longer accepts this PC (revoked or never paired): show the pairing screen.</summary>
public sealed class DeviceNotPairedException : Exception
{
    public DeviceNotPairedException()
        : base("This PC is not paired with the server.")
    {
    }

    public DeviceNotPairedException(string message)
        : base(message)
    {
    }

    public DeviceNotPairedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
