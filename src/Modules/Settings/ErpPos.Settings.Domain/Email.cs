using ErpPos.SharedKernel;

namespace ErpPos.Settings.Domain;

/// <summary>The company's outgoing mail server (one row). The password is stored encrypted by the Hub (never sent back to PCs).</summary>
public sealed class EmailSettings : Entity
{
    public string? Host { get; set; }

    public int Port { get; set; } = 587;

    public bool UseSsl { get; set; } = true;

    public string? UserName { get; set; }

    /// <summary>Encrypted with the Hub's data-protection keys.</summary>
    public string? ProtectedPassword { get; set; }

    public string? FromAddress { get; set; }

    public string? FromName { get; set; }

    public bool IsEnabled { get; set; }
}

public enum OutboxStatus
{
    Pending = 0,
    Sent = 1,

    /// <summary>Gave up after the last attempt (can be retried by hand).</summary>
    Failed = 2,
}

/// <summary>An email waiting to go (Hub outbox, PHASE-00): saved first, sent by the Hub in the background with retries.</summary>
public sealed class OutboxMessage : Entity, INotAudited
{
    private OutboxMessage()
    {
    }

    public OutboxMessage(string to, string subject, string body)
    {
        To = to;
        Subject = subject;
        Body = body;
    }

    public string To { get; private set; } = string.Empty;

    public string Subject { get; private set; } = string.Empty;

    public string Body { get; private set; } = string.Empty;

    public string? AttachmentName { get; set; }

    public byte[]? Attachment { get; set; }

    /// <summary>What was emailed (sales document, statement …), for the outbox list.</summary>
    public string? SourceType { get; set; }

    public Guid? SourceId { get; set; }

    public OutboxStatus Status { get; set; }

    public int Attempts { get; set; }

    public string? LastError { get; set; }

    public DateTime? NextAttemptUtc { get; set; }

    public DateTime? SentAtUtc { get; set; }
}
