using System.Text.Json;
using ErpPos.Identity.Application;
using ErpPos.Identity.Domain;
using ErpPos.Platform.Contracts;
using ErpPos.Platform.Data;
using ErpPos.Platform.Data.Platform;
using ErpPos.Settings.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.SignalR;

namespace ErpPos.Platform.Hub.Cloud;

/// <summary>
/// Keeps the Server PC in step with ERP SaaS (POS-LAN-PLAN §6, phase 1 = download):
/// at start and every 60 s when paired — heartbeat (PCs up, revocations down), then each entity:
/// first a full snapshot, afterwards only what changed. Stock every 5 minutes; every 6 hours the id
/// lists, so rows hard-deleted in ERP SaaS are switched off here. With no internet nothing happens and
/// the shop keeps selling from what it has; the next cycle catches up.
/// </summary>
public sealed partial class CloudSyncService(
    IServiceScopeFactory scopes,
    CloudLinkStore link,
    CloudClient client,
    ServerIdentity server,
    ServerInfoProvider info,
    Microsoft.AspNetCore.SignalR.IHubContext<LiveUpdatesHub> live,
    ILogger<CloudSyncService> log) : BackgroundService
{
    /// <summary>Live topic sent after a sync brought changes (see <see cref="LiveHub.ChangedEvent"/>).</summary>
    public const string CloudCatalogTopic = CloudRoutes.CatalogTopic;

    /// <summary>Rows that came in during the current cycle.</summary>
    private int _changed;

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StockInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ReconcileInterval = TimeSpan.FromHours(6);

    private readonly SemaphoreSlim _wake = new(0);
    private readonly SemaphoreSlim _running = new(1, 1);
    private DateTime? _lastReconcileUtc;

    public bool Online { get; private set; }

    public bool Syncing { get; private set; }

    public DateTime? LastPullAtUtc { get; private set; }

    public DateTime? LastStockAtUtc { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>Sync now (after pairing, or "Sync now" on the server page).</summary>
    public void TriggerNow() => _wake.Release();

    /// <summary>A new pairing: everything is downloaded again from the start.</summary>
    public async Task ResetAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpPosDbContext>();
        await db.Set<CloudCursor>().ExecuteDeleteAsync(ct).ConfigureAwait(false);
        (LastPullAtUtc, LastStockAtUtc, LastError, _lastReconcileUtc) = (null, null, null, null);
    }

    public override void Dispose()
    {
        _wake.Dispose();
        _running.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (link.Current is not null)
            {
                await RunCycleAsync(stoppingToken).ConfigureAwait(false);
            }

            try
            {
                await _wake.WaitAsync(Interval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public async Task RunCycleAsync(CancellationToken ct)
    {
        var state = link.Current;
        var token = link.Token;
        if (state is null || token is null)
        {
            LastError = state is null ? null : "The ERP SaaS token can't be read on this PC: pair the server again.";
            return;
        }

        if (!await _running.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return; // a cycle is already running
        }

        await CycleAsync(state, token, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Refresh button on the POS: everything we sync (users, products, prices, tables, customers, stock…) is
    /// downloaded again and updated in place. Nothing local is deleted — sales, payments, shifts and stock movements
    /// made here are never touched. Waits for a running cycle to finish first.
    /// </summary>
    public async Task<bool> RefreshAllAsync(CancellationToken ct)
    {
        var state = link.Current;
        var token = link.Token;
        if (state is null || token is null || !await _running.WaitAsync(TimeSpan.FromMinutes(10), ct).ConfigureAwait(false))
        {
            return false;
        }

        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ErpPosDbContext>();
            await db.Set<CloudCursor>().ExecuteDeleteAsync(ct).ConfigureAwait(false); // positions only; the cloud ↔ local map stays
        }

        LastStockAtUtc = null;
        await CycleAsync(state, token, ct).ConfigureAwait(false);
        return LastError is null;
    }

    /// <summary>One sync cycle; the caller holds <see cref="_running"/>, released here.</summary>
    private async Task CycleAsync(CloudLinkState state, string token, CancellationToken ct)
    {
        Syncing = true;
        _changed = 0;
        try
        {
            await HeartbeatAsync(state, token, ct).ConfigureAwait(false);

            // Sales first: they matter most, and the stock figure below then already includes them.
            await PushAsync(state, token, ct).ConfigureAwait(false);

            var items = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var (entity, order) in Importers())
            {
                _ = order;
                await PullEntityAsync(state, token, entity, items, ct).ConfigureAwait(false);
            }

            var now = DateTime.UtcNow;
            if (LastStockAtUtc is null || now - LastStockAtUtc >= StockInterval)
            {
                await PullStockAsync(state, token, ct).ConfigureAwait(false);
                LastStockAtUtc = now;
            }

            if (_lastReconcileUtc is null || now - _lastReconcileUtc >= ReconcileInterval)
            {
                await ReconcileAsync(state, token, ct).ConfigureAwait(false);
                _lastReconcileUtc = now;
            }

            (Online, LastPullAtUtc, LastError) = (true, now, null);

            // Something new from ERP SaaS (a price, a product, a table…): open POS screens reload what they show.
            if (_changed > 0)
            {
                await live.Clients.All.SendAsync(LiveHub.ChangedEvent,
                    new ChangeNotice(CloudCatalogTopic, null, DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
            }
        }
        catch (CloudException e)
        {
            Online = false;
            LastError = e.Unauthorized ? "ERP SaaS refused this server (revoked or replaced): pair it again." : e.Message;
            LogSkipped(log, e.Message);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LastError = e.Message;
            LogFailed(log, e);
        }
        finally
        {
            Syncing = false;
            _running.Release();
        }
    }

    public async Task<IReadOnlyList<CloudEntityStatusDto>> EntityStatusAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpPosDbContext>();
        var cursors = await db.Set<CloudCursor>().AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        return Importers().Select(i => cursors.FirstOrDefault(c => c.Entity == i.Entity) is { } c
                ? new CloudEntityStatusDto(c.Entity, c.BootstrappedAtUtc is not null, c.LastPullAtUtc, c.Rows, c.LastError)
                : new CloudEntityStatusDto(i.Entity, false, null, 0, null))
            .ToList();
    }

    private List<(string Entity, int Order)> Importers()
    {
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetServices<ICloudImporter>().OrderBy(i => i.Order).Select(i => (i.Entity, i.Order)).ToList();
    }

    // ---- heartbeat ------------------------------------------------------------------------------

    private async Task HeartbeatAsync(CloudLinkState state, string token, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpPosDbContext>();
        var devices = await db.Set<Device>().AsNoTracking().Where(d => !d.IsDeleted).ToListAsync(ct).ConfigureAwait(false);
        var now = DateTime.UtcNow;
        var list = devices.Select(d => new
        {
            device_uid = d.Id.ToString("N"),
            name = d.Name,
            type = d.Kind switch { DeviceKind.Production => "production", DeviceKind.Pos => "pos", _ => "backoffice" },
            status = !d.IsRevoked && d.LastSeenAtUtc is { } seen && now - seen < TimeSpan.FromMinutes(3) ? "online" : "offline",
            last_seen_at = d.LastSeenAtUtc,
        }).Prepend(new
        {
            device_uid = server.ServerId.ToString("N"),
            name = server.ServerName,
            type = "server",
            status = "online",
            last_seen_at = (DateTime?)now,
        }).ToList();

        var answer = await client.HeartbeatAsync(state.BaseUrl, token, new { app_version = info.Current().AppVersion, queue_size = 0, devices = list }, ct).ConfigureAwait(false);

        // PCs revoked in ERP SaaS → logged out here at once.
        if (answer.TryGetProperty("revoked_devices", out var revoked) && revoked.ValueKind == JsonValueKind.Array)
        {
            var deviceService = scope.ServiceProvider.GetRequiredService<DeviceService>();
            foreach (var uid in revoked.EnumerateArray().Select(e => e.GetString()))
            {
                if (Guid.TryParseExact(uid, "N", out var id) && devices.FirstOrDefault(d => d.Id == id) is { IsRevoked: false })
                {
                    await deviceService.RevokeAsync(id, ct).ConfigureAwait(false);
                    LogRevoked(log, id);
                }
            }
        }
    }

    // ---- master data ----------------------------------------------------------------------------

    private async Task PullEntityAsync(CloudLinkState state, string token, string entity, Dictionary<string, object> items, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpPosDbContext>();
        var importer = scope.ServiceProvider.GetServices<ICloudImporter>().First(i => i.Entity == entity);
        var context = new CloudImportContext(db, await CompanyIdAsync(db, ct).ConfigureAwait(false), items);
        var cursor = await db.Set<CloudCursor>().FirstOrDefaultAsync(c => c.Entity == entity, ct).ConfigureAwait(false);
        if (cursor is null)
        {
            cursor = new CloudCursor(entity);
            db.Add(cursor);
        }

        var rowsSeen = 0;
        try
        {
            if (cursor.Cursor is null)
            {
                // First time: the full snapshot, page by page. The changes cursor is taken from the first
                // page (its time is before the snapshot), so nothing changed meanwhile is missed.
                long afterId = 0;
                string? startCursor = null;
                while (true)
                {
                    var page = await client.BootstrapAsync(state.BaseUrl, token, entity, afterId, ct).ConfigureAwait(false);
                    startCursor ??= page.GetProperty("cursor").GetString();
                    rowsSeen += await ImportPageAsync(importer, context, page, ct).ConfigureAwait(false);
                    if (!page.GetProperty("has_more").GetBoolean())
                    {
                        break;
                    }

                    afterId = page.GetProperty("next_after_id").GetInt64();
                }

                (cursor.Cursor, cursor.BootstrappedAtUtc) = (startCursor, DateTime.UtcNow);
            }
            else
            {
                while (true)
                {
                    var page = await client.ChangesAsync(state.BaseUrl, token, entity, cursor.Cursor ?? string.Empty, ct).ConfigureAwait(false);
                    rowsSeen += await ImportPageAsync(importer, context, page, ct).ConfigureAwait(false);
                    cursor.Cursor = page.GetProperty("cursor").GetString();
                    if (!page.GetProperty("has_more").GetBoolean())
                    {
                        break;
                    }

                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                }
            }

            (cursor.LastPullAtUtc, cursor.Rows, cursor.LastError) = (DateTime.UtcNow, rowsSeen, null);
            _changed += rowsSeen;
        }
        catch (CloudException)
        {
            throw; // offline / refused: stop the whole cycle
        }
        catch (Exception e) when (e is DbUpdateException or InvalidOperationException or ArgumentException or KeyNotFoundException or JsonException or FormatException)
        {
            // One bad entity doesn't stop the others; it is retried next cycle from the same cursor.
            LogImportFailed(log, e, entity);
            db.ChangeTracker.Clear();
            cursor = await db.Set<CloudCursor>().FirstOrDefaultAsync(c => c.Entity == entity, ct).ConfigureAwait(false) ?? db.Add(new CloudCursor(entity)).Entity;
            cursor.LastError = (e.InnerException ?? e).Message is { Length: > 900 } long_ ? long_[..900] : (e.InnerException ?? e).Message;
            cursor.LastPullAtUtc = DateTime.UtcNow;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static async Task<int> ImportPageAsync(ICloudImporter importer, CloudImportContext context, JsonElement page, CancellationToken ct)
    {
        var rows = page.GetProperty("rows").EnumerateArray().ToList();
        if (rows.Count > 0)
        {
            await importer.ImportAsync(rows, context, ct).ConfigureAwait(false);
            await context.Db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return rows.Count;
    }

    private const int PushBatch = 200;

    /// <summary>Waiting / quarantined counts for the status card (refreshed each cycle).</summary>
    public (int Waiting, int Quarantined, DateTime? OldestWaitingUtc) Outbox { get; private set; }

    /// <summary>
    /// Sales made here → ERP SaaS (P4), oldest first, 200 per call. Applied / duplicate: done (cloud id kept).
    /// Rejected: quarantined with the reason (kept, shown, retried after a fix). An event that can't be built yet
    /// (e.g. its product isn't in ERP SaaS) waits and is retried. No internet: the cycle stops, nothing is lost.
    /// </summary>
    private async Task PushAsync(CloudLinkState state, string token, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpPosDbContext>();
        var sources = new Dictionary<string, ICloudEventSource>(StringComparer.Ordinal);
        foreach (var source in scope.ServiceProvider.GetServices<ICloudEventSource>())
        {
            foreach (var type in source.Types)
            {
                sources[type] = source;
            }
        }

        var types = sources.Keys.ToList();
        var context = new CloudImportContext(db, await CompanyIdAsync(db, ct).ConfigureAwait(false));
        while (types.Count > 0)
        {
            var now = DateTime.UtcNow;
            var batch = await db.Set<SyncOutboxEntry>()
                .Where(e => e.Status == SyncOutboxStatus.Pending && types.Contains(e.Type) && e.CreatedAtUtc >= state.PairedAtUtc
                    && (e.NextAttemptAtUtc == null || e.NextAttemptAtUtc <= now))
                .OrderBy(e => e.Seq).Take(PushBatch).ToListAsync(ct).ConfigureAwait(false);
            if (batch.Count == 0)
            {
                break;
            }

            var events = new List<object>();
            var sent = new List<SyncOutboxEntry>();
            foreach (var entry in batch)
            {
                try
                {
                    var payload = await sources[entry.Type].BuildAsync(entry, context, ct).ConfigureAwait(false);
                    events.Add(new { event_id = entry.Id, seq = entry.Seq, type = entry.Type, payload });
                    sent.Add(entry);
                }
                catch (CloudEventException e)
                {
                    // Not sendable yet (e.g. a product made here): try again later, reason shown on the status card.
                    (entry.LastError, entry.NextAttemptAtUtc) = (e.Message, now.AddMinutes(15));
                    entry.Attempts++;
                }
            }

            if (events.Count > 0)
            {
                var answer = await client.PushAsync(state.BaseUrl, token, events, ct).ConfigureAwait(false);
                var results = answer.GetProperty("results").EnumerateArray()
                    .Where(r => Guid.TryParse(r.GetProperty("event_id").GetString(), out _))
                    .ToDictionary(r => Guid.Parse(r.GetProperty("event_id").GetString()!), r => r);
                foreach (var entry in sent)
                {
                    entry.Attempts++;
                    if (!results.TryGetValue(entry.Id, out var result))
                    {
                        entry.NextAttemptAtUtc = now.AddMinutes(1); // no answer for it: send again
                        continue;
                    }

                    if (result.GetProperty("status").GetString() is "applied" or "duplicate")
                    {
                        entry.Status = SyncOutboxStatus.Acked;
                        entry.AckedAtUtc = now;
                        entry.LastError = null;
                        entry.CloudRef = result.TryGetProperty("cloud_ref", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetInt64() : null;
                        if (entry.CloudRef is { } cloudId && entry.Type == "sale.completed")
                        {
                            await context.MapAsync("pos_sales", cloudId, entry.AggregateId, ct).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        entry.Status = SyncOutboxStatus.Quarantined;
                        var error = result.TryGetProperty("error", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()! : "Refused by ERP SaaS.";
                        entry.LastError = error.Length > 900 ? error[..900] : error;
                    }
                }
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            if (batch.Count < PushBatch)
            {
                break;
            }
        }

        Outbox = (
            await db.Set<SyncOutboxEntry>().CountAsync(e => e.Status == SyncOutboxStatus.Pending && e.CreatedAtUtc >= state.PairedAtUtc, ct).ConfigureAwait(false),
            await db.Set<SyncOutboxEntry>().CountAsync(e => e.Status == SyncOutboxStatus.Quarantined, ct).ConfigureAwait(false),
            await db.Set<SyncOutboxEntry>().Where(e => e.Status == SyncOutboxStatus.Pending && e.CreatedAtUtc >= state.PairedAtUtc)
                .MinAsync(e => (DateTime?)e.CreatedAtUtc, ct).ConfigureAwait(false));
    }

    /// <summary>Quarantined events sent again (after the cause was fixed in ERP SaaS).</summary>
    public async Task<int> RetryQuarantinedAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpPosDbContext>();
        var count = await db.Set<SyncOutboxEntry>().Where(e => e.Status == SyncOutboxStatus.Quarantined)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, SyncOutboxStatus.Pending).SetProperty(e => e.NextAttemptAtUtc, (DateTime?)null), ct)
            .ConfigureAwait(false);
        TriggerNow();
        return count;
    }

    /// <summary>What is waiting or refused (newest first) for the status card.</summary>
    public async Task<IReadOnlyList<SyncOutboxEntry>> OutboxProblemsAsync(int take, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpPosDbContext>();
        return await db.Set<SyncOutboxEntry>().AsNoTracking()
            .Where(e => e.Status == SyncOutboxStatus.Quarantined || (e.Status == SyncOutboxStatus.Pending && e.LastError != null))
            .OrderByDescending(e => e.Seq).Take(take).ToListAsync(ct).ConfigureAwait(false);
    }

    private async Task PullStockAsync(CloudLinkState state, string token, CancellationToken ct)
    {
        var answer = await client.StockAsync(state.BaseUrl, token, ct).ConfigureAwait(false);
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpPosDbContext>();
        var importer = scope.ServiceProvider.GetRequiredService<ICloudStockImporter>();
        var context = new CloudImportContext(db, await CompanyIdAsync(db, ct).ConfigureAwait(false));
        try
        {
            var window = scope.ServiceProvider.GetService<ICloudStockWindow>();
            var (since, synced) = window is null
                ? (state.PairedAtUtc, (IReadOnlySet<Guid>)new HashSet<Guid>())
                : await window.GetAsync(context, state.PairedAtUtc, ct).ConfigureAwait(false);
            _changed += await importer.ApplyAsync(answer.GetProperty("rows").EnumerateArray().ToList(), context, since, synced, ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException e)
        {
            LogStockFailed(log, e);
        }
    }

    /// <summary>Rows hard-deleted in ERP SaaS: still mapped here, missing from its id list → switched off.</summary>
    private async Task ReconcileAsync(CloudLinkState state, string token, CancellationToken ct)
    {
        foreach (var (entity, _) in Importers())
        {
            var answer = await client.IdsAsync(state.BaseUrl, token, entity, ct).ConfigureAwait(false);
            var live = answer.GetProperty("ids").EnumerateArray().Select(e => e.GetInt64()).ToHashSet();
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ErpPosDbContext>();
            var gone = await db.Set<CloudMapEntry>().AsNoTracking().Where(m => m.Entity == entity).ToListAsync(ct).ConfigureAwait(false);
            var localIds = gone.Where(m => !live.Contains(m.CloudId)).Select(m => m.LocalId).ToList();
            if (localIds.Count == 0)
            {
                continue;
            }

            var importer = scope.ServiceProvider.GetServices<ICloudImporter>().First(i => i.Entity == entity);
            await importer.RemoveAsync(localIds, new CloudImportContext(db, await CompanyIdAsync(db, ct).ConfigureAwait(false)), ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "ERP SaaS sync skipped: {Reason}")]
    private static partial void LogSkipped(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "ERP SaaS sync failed")]
    private static partial void LogFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Information, Message = "PC {DeviceId} revoked from ERP SaaS")]
    private static partial void LogRevoked(ILogger logger, Guid deviceId);

    [LoggerMessage(Level = LogLevel.Error, Message = "ERP SaaS import of {Entity} failed")]
    private static partial void LogImportFailed(ILogger logger, Exception error, string entity);

    [LoggerMessage(Level = LogLevel.Error, Message = "ERP SaaS stock import failed")]
    private static partial void LogStockFailed(ILogger logger, Exception error);

    private static async Task<Guid> CompanyIdAsync(ErpPosDbContext db, CancellationToken ct) =>
        await db.Set<Company>().Select(c => c.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
}
