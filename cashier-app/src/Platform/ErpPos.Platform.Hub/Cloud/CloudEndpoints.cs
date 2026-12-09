using System.Text.Json;
using ErpPos.Identity.Api;
using ErpPos.Identity.Application;
using ErpPos.Identity.Contracts;
using ErpPos.Platform.Contracts;

namespace ErpPos.Platform.Hub.Cloud;

/// <summary>Server & PCs → ERP SaaS: pair this Server PC, see the sync status, sync now, unpair.</summary>
public static class CloudEndpoints
{
    private const string Manage = "settings.manage";

    public static IEndpointRouteBuilder MapCloudEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(CloudRoutes.Status, async (CloudLinkStore link, CloudSyncService sync, CancellationToken ct) =>
        {
            var state = link.Current;
            return Results.Ok(new CloudStatusDto(
                state is not null,
                state?.BaseUrl,
                state?.CompanyName,
                state?.Branches ?? [],
                state?.PairedAtUtc,
                sync.Online,
                sync.Syncing,
                sync.LastPullAtUtc,
                sync.LastStockAtUtc,
                sync.LastError,
                state is null ? [] : await sync.EntityStatusAsync(ct).ConfigureAwait(false),
                sync.Outbox.Waiting,
                sync.Outbox.Quarantined,
                sync.Outbox.OldestWaitingUtc,
                state is null ? [] : (await sync.OutboxProblemsAsync(20, ct).ConfigureAwait(false))
                    .Select(e => new CloudOutboxProblemDto(e.Id, e.Type, e.AggregateId, e.CreatedAtUtc, e.Status == ErpPos.Platform.Data.Platform.SyncOutboxStatus.Quarantined, e.LastError))
                    .ToList()));
        }).RequirePermission(Manage);

        app.MapPost(CloudRoutes.RetryQuarantined, async (CloudSyncService sync, CancellationToken ct) =>
        {
            var count = await sync.RetryQuarantinedAsync(ct).ConfigureAwait(false);
            return Results.Ok(new CloudResult(true, null, count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }).RequirePermission(Manage);

        app.MapPost(CloudRoutes.Pair, async (CloudPairRequest r, CloudLinkStore link, CloudClient client, CloudSyncService sync, ServerIdentity server,
            ServerInfoProvider info, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(r.BaseUrl) || string.IsNullOrWhiteSpace(r.Code))
            {
                return Results.Ok(new CloudResult(false, "cloud.input", "Enter the ERP SaaS address and the pairing code."));
            }

            JsonElement answer;
            try
            {
                answer = await client.PairAsync(r.BaseUrl, r.Code, server.ServerName, info.Current().AppVersion, ct).ConfigureAwait(false);
            }
            catch (CloudException e)
            {
                return Results.Ok(new CloudResult(false, "cloud.pair", e.Message));
            }

            await SaveLinkAsync(answer, r.BaseUrl, link, sync, ct).ConfigureAwait(false);
            sync.TriggerNow();
            return Results.Ok(new CloudResult(true, null, null));
        }).RequirePermission(Manage);

        // First run from the login screen: the owner's ERP SaaS e-mail and password connect this server and sign in.
        // Only while the server is not connected yet (afterwards it is Settings → Server & devices, admins only);
        // DeviceGate already limits it to PCs paired with this server.
        app.MapPost(CloudRoutes.ConnectLogin, async (CloudConnectLoginRequest r, CloudLinkStore link, CloudClient client, CloudSyncService sync,
            ServerIdentity server, ServerInfoProvider info, LoginService login, CancellationToken ct) =>
        {
            if (link.Current is not null)
            {
                return Results.Ok(LoginResult.Failed("cloud.already_connected"));
            }

            if (string.IsNullOrWhiteSpace(r.BaseUrl) || string.IsNullOrWhiteSpace(r.Email) || string.IsNullOrEmpty(r.Password))
            {
                return Results.Ok(LoginResult.Failed("password.wrong"));
            }

            JsonElement answer;
            try
            {
                answer = await client.PairLoginAsync(r.BaseUrl, r.Email.Trim(), r.Password, server.ServerName, info.Current().AppVersion, ct).ConfigureAwait(false);
            }
            catch (CloudException e)
            {
                return Results.Ok(LoginResult.Failed(e.ErrorCode switch
                {
                    "auth.failed" => "password.wrong",
                    "pair.forbidden" => "cloud.forbidden",
                    "cloud.certificate" => "cloud.certificate",
                    _ => "cloud.connect",
                }));
            }

            await SaveLinkAsync(answer, r.BaseUrl, link, sync, ct).ConfigureAwait(false);

            // Download now (users first), so the password is checked here like every later sign-in.
            await sync.RunCycleAsync(ct).ConfigureAwait(false);
            return Results.Ok(await login.PasswordLoginAsync(new PasswordLoginRequest(r.Email, r.Password), ct).ConfigureAwait(false));
        }).AllowAnonymous();

        app.MapPost(CloudRoutes.SyncNow, (CloudSyncService sync) =>
        {
            sync.TriggerNow();
            return Results.Ok(new CloudResult(true, null, null));
        }).RequirePermission(Manage);

        app.MapPost(CloudRoutes.Unpair, (CloudLinkStore link) =>
        {
            link.Clear();
            return Results.Ok(new CloudResult(true, null, null));
        }).RequirePermission(Manage);

        // POS refresh button: any signed-in user, waits until the download is done. Updates in place; deletes nothing local.
        app.MapPost(CloudRoutes.Refresh, async (CloudLinkStore link, CloudSyncService sync, CancellationToken ct) =>
        {
            if (link.Current is null)
            {
                return Results.Ok(new CloudResult(false, "cloud.not_connected", "This server is not connected to ERP SaaS."));
            }

            return await sync.RefreshAllAsync(ct).ConfigureAwait(false)
                ? Results.Ok(new CloudResult(true, null, null))
                : Results.Ok(new CloudResult(false, "cloud.offline", sync.LastError ?? "ERP SaaS can't be reached now; the POS keeps working with what it has."));
        }).RequireAuthorization();

        // Pull catalog: everything from the start (cursors cleared, the cloud ↔ local map kept, so rows update in place).
        app.MapPost(CloudRoutes.PullCatalog, async (CloudLinkStore link, CloudSyncService sync, CancellationToken ct) =>
        {
            if (link.Current is null)
            {
                return Results.Ok(new CloudResult(false, "cloud.not_connected", "Connect this server to ERP SaaS first."));
            }

            await sync.ResetAsync(ct).ConfigureAwait(false);
            sync.TriggerNow();
            return Results.Ok(new CloudResult(true, null, null));
        }).RequirePermission(Manage);

        return app;
    }

    internal static async Task SaveLinkAsync(JsonElement answer, string baseUrl, CloudLinkStore link, CloudSyncService sync, CancellationToken ct)
    {
        var company = answer.GetProperty("company");
        var previous = link.Current;
        var state = new CloudLinkState
        {
            BaseUrl = CloudClient.NormalizeBaseUrl(baseUrl).TrimEnd('/'),
            HubId = answer.GetProperty("hub_id").GetInt64(),
            CompanyId = company.GetProperty("id").GetInt64(),
            CompanyName = company.GetProperty("name").GetString() ?? string.Empty,
            Branches = answer.GetProperty("branches").EnumerateArray()
                .Select(b => new CloudBranchDto(b.GetProperty("id").GetInt64(), b.GetProperty("name").GetString() ?? string.Empty)).ToList(),
            PairedAtUtc = previous is not null && previous.CompanyId == company.GetProperty("id").GetInt64() ? previous.PairedAtUtc : DateTime.UtcNow,
        };
        link.Save(state, answer.GetProperty("token").GetString()!);

        // A different company (or the first pairing): download everything from the start.
        if (previous is null || previous.CompanyId != state.CompanyId || previous.HubId != state.HubId)
        {
            await sync.ResetAsync(ct).ConfigureAwait(false);
        }
    }
}
