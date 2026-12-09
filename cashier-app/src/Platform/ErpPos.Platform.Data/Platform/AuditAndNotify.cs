using System.Text.Json;
using ErpPos.SharedKernel;
using ErpPos.Platform.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Platform.Data.Platform;

/// <summary>Writes audit events that are not plain data changes (those are logged automatically).</summary>
public interface IAuditLog
{
    /// <summary>Adds the entry to the current unit of work: it is saved with the caller's next SaveChanges.</summary>
    /// <param name="actingUserId">Who acted, when the request has no login yet (e.g. the login itself).</param>
    void Add(string area, string action, string? summary = null, object? details = null, string? entityType = null, Guid? entityId = null, Guid? actingUserId = null);

    /// <summary>Adds and saves at once (for events where nothing else is saved, e.g. a failed login).</summary>
    Task WriteAsync(string area, string action, string? summary = null, object? details = null, string? entityType = null, Guid? entityId = null, Guid? actingUserId = null, CancellationToken cancellationToken = default);
}

/// <summary>Finds the users who should get a notification addressed to a permission (implemented by Identity).</summary>
public interface INotificationAudience
{
    /// <summary>Active users with the permission at any level (admins always).</summary>
    Task<IReadOnlyList<Guid>> UsersWithPermissionAsync(string permission, CancellationToken cancellationToken = default);
}

/// <summary>Pushes "you have a new notification" to the PCs of users (implemented by the Hub with SignalR).</summary>
public interface ILivePush
{
    Task NotifyUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default);
}

/// <summary>Text of a notification: a text key translated on the PC, plus a value and a link.</summary>
/// <param name="Title">Text key, e.g. "Notify_user_locked".</param>
/// <param name="Body">Value shown in the text, e.g. the user name.</param>
public sealed record NotificationMessage(string Kind, string Title, string? Body = null, string? Link = null);

/// <summary>Creates notifications (AUDIT E4) and pushes them live.</summary>
public interface INotifier
{
    Task NotifyUsersAsync(IEnumerable<Guid> userIds, NotificationMessage message, CancellationToken cancellationToken = default);

    Task NotifyPermissionAsync(string permission, NotificationMessage message, CancellationToken cancellationToken = default);
}

public sealed class AuditLog(ErpPosDbContext db, ICurrentActor actor, IClock clock) : IAuditLog
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Add(string area, string action, string? summary = null, object? details = null, string? entityType = null, Guid? entityId = null, Guid? actingUserId = null) =>
        db.Add(new AuditEntry(clock.UtcNow.UtcDateTime, actingUserId ?? actor.UserId, actor.DeviceId, area, action, entityType, entityId,
            Truncate(summary, 500), details is null ? null : JsonSerializer.Serialize(details, Json)));

    public async Task WriteAsync(string area, string action, string? summary = null, object? details = null, string? entityType = null, Guid? entityId = null, Guid? actingUserId = null, CancellationToken cancellationToken = default)
    {
        Add(area, action, summary, details, entityType, entityId, actingUserId);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static string? Truncate(string? text, int max) => text is null || text.Length <= max ? text : text[..(max - 1)] + "…";
}

public sealed class Notifier(ErpPosDbContext db, IClock clock, INotificationAudience audience, ILivePush push) : INotifier
{
    public async Task NotifyUsersAsync(IEnumerable<Guid> userIds, NotificationMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var users = userIds.Distinct().ToList();
        if (users.Count == 0)
        {
            return;
        }

        var now = clock.UtcNow.UtcDateTime;
        foreach (var user in users)
        {
            db.Add(new Notification(user, message.Kind, message.Title, AuditLog.Truncate(message.Body, 500), message.Link, now));
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await push.NotifyUsersAsync(users, cancellationToken).ConfigureAwait(false);
    }

    public async Task NotifyPermissionAsync(string permission, NotificationMessage message, CancellationToken cancellationToken = default) =>
        await NotifyUsersAsync(await audience.UsersWithPermissionAsync(permission, cancellationToken).ConfigureAwait(false), message, cancellationToken).ConfigureAwait(false);
}

/// <summary>Nobody to push to (tests, tools without SignalR).</summary>
public sealed class NoLivePush : ILivePush
{
    public Task NotifyUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>Reading and marking notifications for the logged-in user.</summary>
public sealed class NotificationInbox(ErpPosDbContext db, IClock clock)
{
    public async Task<IReadOnlyList<NotificationDto>> ListAsync(Guid userId, int take, CancellationToken ct = default) =>
        await db.Set<Notification>().AsNoTracking()
            .Where(n => n.UserId == userId && !n.IsDeleted)
            .OrderByDescending(n => n.AtUtc).Take(Math.Clamp(take, 1, 200))
            .Select(n => new NotificationDto(n.Id, n.Kind, n.Title, n.Body, n.Link, n.AtUtc, n.ReadAtUtc != null))
            .ToListAsync(ct).ConfigureAwait(false);

    public Task<int> UnreadCountAsync(Guid userId, CancellationToken ct = default) =>
        db.Set<Notification>().CountAsync(n => n.UserId == userId && n.ReadAtUtc == null && !n.IsDeleted, ct);

    /// <param name="id">One notification, or null for all.</param>
    public async Task MarkReadAsync(Guid userId, Guid? id, CancellationToken ct = default)
    {
        var now = clock.UtcNow.UtcDateTime;
        var rows = await db.Set<Notification>()
            .Where(n => n.UserId == userId && n.ReadAtUtc == null && (id == null || n.Id == id))
            .ToListAsync(ct).ConfigureAwait(false);
        rows.ForEach(n => n.ReadAtUtc = now);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>Audit trail search for the Audit log screen.</summary>
public sealed class AuditQuery(ErpPosDbContext db)
{
    /// <param name="userNames">Resolves user ids to names (Identity), so this platform code needs no user table.</param>
    public async Task<AuditPage> SearchAsync(AuditFilter filter, Func<IReadOnlyCollection<Guid>, Task<IReadOnlyDictionary<Guid, string>>> userNames, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(userNames);
        var q = db.Set<AuditEntry>().AsNoTracking().Where(a => !a.IsDeleted);
        if (filter.FromUtc is { } from)
        {
            q = q.Where(a => a.AtUtc >= from);
        }

        if (filter.ToUtc is { } to)
        {
            q = q.Where(a => a.AtUtc < to);
        }

        if (filter.UserId is { } user)
        {
            q = q.Where(a => a.UserId == user);
        }

        if (!string.IsNullOrWhiteSpace(filter.Module))
        {
            q = q.Where(a => a.Module == filter.Module);
        }

        if (filter.EntityId is { } entity)
        {
            q = q.Where(a => a.EntityId == entity);
        }

        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            var text = filter.Text.Trim();
            q = q.Where(a => (a.Summary != null && a.Summary.Contains(text)) || a.Action.Contains(text) || (a.EntityType != null && a.EntityType.Contains(text)));
        }

        var total = await q.CountAsync(ct).ConfigureAwait(false);
        var take = Math.Clamp(filter.Take, 1, 500);
        var rows = await q.OrderByDescending(a => a.AtUtc).ThenByDescending(a => a.Id)
            .Skip(Math.Max(0, filter.Skip)).Take(take).ToListAsync(ct).ConfigureAwait(false);
        var names = await userNames(rows.Where(r => r.UserId != null).Select(r => r.UserId!.Value).Distinct().ToList()).ConfigureAwait(false);
        return new AuditPage(
            rows.Select(r => new AuditEntryDto(r.Id, r.AtUtc, r.UserId, r.UserId is { } u && names.TryGetValue(u, out var n) ? n : null,
                r.DeviceId, r.Module, r.Action, r.EntityType, r.EntityId, r.Summary, r.Details)).ToList(),
            total);
    }
}
