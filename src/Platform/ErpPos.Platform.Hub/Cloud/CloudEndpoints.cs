using System.Text.Json;
using ErpPos.Identity.Api;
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
                state is null ? [] : await sync.EntityStatusAsync(ct).ConfigureAwait(false)));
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

            var company = answer.GetProperty("company");
            var previous = link.Current;
            var state = new CloudLinkState
            {
                BaseUrl = CloudClient.NormalizeBaseUrl(r.BaseUrl).TrimEnd('/'),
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

            sync.TriggerNow();
            return Results.Ok(new CloudResult(true, null, null));
        }).RequirePermission(Manage);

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

        return app;
    }
}
