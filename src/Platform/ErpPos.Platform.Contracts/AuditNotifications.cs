namespace ErpPos.Platform.Contracts;

public static class PlatformApi
{
    /// <summary>GET with filters (needs "audit.view").</summary>
    public const string Audit = "/api/v1/audit";

    /// <summary>GET the logged-in user's latest notifications.</summary>
    public const string Notifications = "/api/v1/notifications";

    public const string NotificationsUnread = "/api/v1/notifications/unread-count";

    /// <summary>POST: mark one read ({id}) or all ("all").</summary>
    public const string NotificationRead = "/api/v1/notifications/{id}/read";
}

/// <summary>A notification of the logged-in user. <see cref="Title"/> is a text key (translated on the PC).</summary>
public sealed record NotificationDto(Guid Id, string Kind, string Title, string? Body, string? Link, DateTime AtUtc, bool IsRead);

public sealed record UnreadCount(int Count);

/// <summary>One line of the audit trail.</summary>
/// <param name="Action">"created" / "updated" / "deleted" or an event code like "login.failed".</param>
/// <param name="Details">JSON with old and new values or event details.</param>
public sealed record AuditEntryDto(Guid Id, DateTime AtUtc, Guid? UserId, string? UserName, Guid? DeviceId, string Module, string Action,
    string? EntityType, Guid? EntityId, string? Summary, string? Details);

public sealed record AuditPage(IReadOnlyList<AuditEntryDto> Items, int Total);

/// <summary>Audit search. Dates are UTC; <paramref name="ToUtc"/> is exclusive.</summary>
public sealed record AuditFilter(DateTime? FromUtc, DateTime? ToUtc, Guid? UserId, string? Module, string? Text, Guid? EntityId, int Skip = 0, int Take = 100);
