using ErpPos.SharedKernel;

namespace ErpPos.Platform.Data.Platform;

/// <summary>
/// One line of the audit trail (AUDIT E3: one table for every module). Data changes are written
/// automatically by <see cref="AuditInterceptor"/>; events without a data change (login failed,
/// approval given) through <see cref="IAuditLog"/>.
/// </summary>
public sealed class AuditEntry : Entity, INotAudited
{
    private AuditEntry()
    {
    }

    public AuditEntry(DateTime atUtc, Guid? userId, Guid? deviceId, string module, string action, string? entityType, Guid? entityId, string? summary, string? details)
    {
        AtUtc = atUtc;
        UserId = userId;
        DeviceId = deviceId;
        Module = module;
        Action = action;
        EntityType = entityType;
        EntityId = entityId;
        Summary = summary;
        Details = details;
    }

    public DateTime AtUtc { get; private set; }

    public Guid? UserId { get; private set; }

    /// <summary>e.g. "settings", "identity", "pos".</summary>
    public string Module { get; private set; } = string.Empty;

    /// <summary>"created", "updated", "deleted" for data changes; event codes like "login.failed" otherwise.</summary>
    public string Action { get; private set; } = string.Empty;

    /// <summary>CLR name of the changed record, e.g. "Company", "TaxCode".</summary>
    public string? EntityType { get; private set; }

    public Guid? EntityId { get; private set; }

    /// <summary>Short human text (record name, changed field names…).</summary>
    public string? Summary { get; private set; }

    /// <summary>JSON: changed fields with old and new values, or event details.</summary>
    public string? Details { get; private set; }
}

/// <summary>An in-app notification for one user (AUDIT E4: the notification centre).</summary>
public sealed class Notification : Entity, INotAudited
{
    private Notification()
    {
    }

    public Notification(Guid userId, string kind, string title, string? body, string? link, DateTime atUtc)
    {
        UserId = userId;
        Kind = kind;
        Title = title;
        Body = body;
        Link = link;
        AtUtc = atUtc;
    }

    public Guid UserId { get; private set; }

    /// <summary>e.g. "user.locked", "device.paired", "approval.waiting", "stock.low".</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>Text key translated on the PCs (e.g. "Notify_user_locked"), or plain text.</summary>
    public string Title { get; private set; } = string.Empty;

    /// <summary>Value shown in the text, e.g. the user name.</summary>
    public string? Body { get; private set; }

    /// <summary>Where a click goes, e.g. "users".</summary>
    public string? Link { get; private set; }

    public DateTime AtUtc { get; private set; }

    public DateTime? ReadAtUtc { get; set; }
}
