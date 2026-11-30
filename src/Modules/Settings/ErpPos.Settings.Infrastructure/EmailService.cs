using System.Net;
using System.Net.Mail;
using System.Text.RegularExpressions;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.Settings.Domain;
using ErpPos.SharedKernel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Settings.Infrastructure;

/// <summary>Sends one message; replaced in tests.</summary>
public interface IMailTransport
{
    Task SendAsync(EmailSettings settings, string? password, OutboxMessage message, CancellationToken cancellationToken);
}

/// <summary>SMTP through System.Net.Mail.</summary>
public sealed class SmtpMailTransport : IMailTransport
{
    public async Task SendAsync(EmailSettings settings, string? password, OutboxMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(message);
        using var client = new SmtpClient(settings.Host, settings.Port) { EnableSsl = settings.UseSsl, DeliveryMethod = SmtpDeliveryMethod.Network };
        if (!string.IsNullOrWhiteSpace(settings.UserName))
        {
            client.Credentials = new NetworkCredential(settings.UserName, password);
        }

        using var mail = new MailMessage
        {
            From = new MailAddress(settings.FromAddress!, settings.FromName),
            Subject = message.Subject,
            Body = message.Body,
            IsBodyHtml = false,
        };
        foreach (var to in message.To.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            mail.To.Add(to);
        }

        using var stream = message.Attachment is { } bytes ? new MemoryStream(bytes) : null;
        if (stream is not null)
        {
            mail.Attachments.Add(new Attachment(stream, message.AttachmentName ?? "document.pdf", "application/pdf"));
        }

        await client.SendMailAsync(mail, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Email settings and the Hub outbox: messages are saved first, then sent in the background (every
/// half minute) with retries (1, 5, 15, 60 minutes, then failed — can be retried by hand).
/// </summary>
public sealed partial class EmailService(ErpPosDbContext db, IDataProtectionProvider protection, IMailTransport transport, IClock clock) : IEmailOutbox
{
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(60)];

    private IDataProtector Protector => protection.CreateProtector("ErpPos.Email.Password.v1");

    [GeneratedRegex(@"^[^@\s;,]+@[^@\s;,]+\.[^@\s;,]+$")]
    private static partial Regex AddressPattern();

    public static bool ValidAddresses(string? to) =>
        !string.IsNullOrWhiteSpace(to) && to.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).All(a => AddressPattern().IsMatch(a));

    private async Task<EmailSettings> SettingsAsync(CancellationToken ct)
    {
        var s = await db.Set<EmailSettings>().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (s is null)
        {
            s = new EmailSettings();
            db.Add(s);
        }

        return s;
    }

    public async Task<EmailSettingsDto> GetSettingsAsync(CancellationToken ct = default)
    {
        var s = await db.Set<EmailSettings>().AsNoTracking().FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? new EmailSettings();
        return new EmailSettingsDto(s.Host, s.Port, s.UseSsl, s.UserName, !string.IsNullOrEmpty(s.ProtectedPassword), s.FromAddress, s.FromName, s.IsEnabled);
    }

    public async Task<EmailResult> SaveSettingsAsync(SaveEmailSettingsRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.IsEnabled && (string.IsNullOrWhiteSpace(r.Host) || r.Port is <= 0 or > 65535 || !ValidAddresses(r.FromAddress)))
        {
            return EmailResult.Fail("email.settings", "Enter the mail server, its port and a valid sender address.");
        }

        var s = await SettingsAsync(ct).ConfigureAwait(false);
        (s.Host, s.Port, s.UseSsl, s.UserName, s.FromAddress, s.FromName, s.IsEnabled) =
            (r.Host?.Trim(), r.Port, r.UseSsl, string.IsNullOrWhiteSpace(r.UserName) ? null : r.UserName.Trim(), r.FromAddress?.Trim(),
                string.IsNullOrWhiteSpace(r.FromName) ? null : r.FromName.Trim(), r.IsEnabled);
        if (r.Password is not null)
        {
            s.ProtectedPassword = r.Password.Length == 0 ? null : Protector.Protect(r.Password);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new EmailResult(true, null, null, s.Id);
    }

    public async Task<EmailResult> EnqueueAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!ValidAddresses(message.To))
        {
            return EmailResult.Fail("email.address", "Enter a valid email address.");
        }

        var settings = await db.Set<EmailSettings>().AsNoTracking().FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (settings is not { IsEnabled: true })
        {
            return EmailResult.Fail("email.disabled", "Email is not set up. Enter the mail server in Settings → Email.");
        }

        var row = new OutboxMessage(message.To.Trim(), message.Subject, message.Body)
        {
            AttachmentName = message.AttachmentName,
            Attachment = message.Attachment,
            SourceType = message.SourceType,
            SourceId = message.SourceId,
            NextAttemptUtc = clock.UtcNow.UtcDateTime,
        };
        db.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new EmailResult(true, null, null, row.Id);
    }

    /// <summary>Sends what's due. Returns how many went out.</summary>
    public async Task<int> SendDueAsync(CancellationToken ct = default)
    {
        var settings = await db.Set<EmailSettings>().AsNoTracking().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (settings is not { IsEnabled: true })
        {
            return 0;
        }

        var password = settings.ProtectedPassword is { } p ? Protector.Unprotect(p) : null;
        var now = clock.UtcNow.UtcDateTime;
        var due = await db.Set<OutboxMessage>().Where(m => m.Status == OutboxStatus.Pending && (m.NextAttemptUtc == null || m.NextAttemptUtc <= now))
            .OrderBy(m => m.CreatedAtUtc).Take(20).ToListAsync(ct).ConfigureAwait(false);
        var sent = 0;
        foreach (var m in due)
        {
            try
            {
                await transport.SendAsync(settings, password, m, ct).ConfigureAwait(false);
                (m.Status, m.SentAtUtc, m.LastError) = (OutboxStatus.Sent, clock.UtcNow.UtcDateTime, null);
                sent++;
            }
            catch (Exception ex) when (ex is SmtpException or InvalidOperationException or FormatException or IOException)
            {
                m.LastError = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
                if (m.Attempts >= Backoff.Length)
                {
                    m.Status = OutboxStatus.Failed;
                }
                else
                {
                    m.NextAttemptUtc = clock.UtcNow.UtcDateTime + Backoff[m.Attempts];
                }
            }

            m.Attempts++;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return sent;
    }

    public async Task<IReadOnlyList<OutboxDto>> OutboxAsync(int? status, CancellationToken ct = default) =>
        (await db.Set<OutboxMessage>().AsNoTracking().Where(m => status == null || (int)m.Status == status).OrderByDescending(m => m.CreatedAtUtc).Take(300)
            .Select(m => new { m.Id, m.To, m.Subject, m.AttachmentName, m.Status, m.Attempts, m.LastError, m.CreatedAtUtc, m.SentAtUtc, m.SourceType })
            .ToListAsync(ct).ConfigureAwait(false))
        .Select(m => new OutboxDto(m.Id, m.To, m.Subject, m.AttachmentName, (int)m.Status, m.Attempts, m.LastError, m.CreatedAtUtc, m.SentAtUtc, m.SourceType)).ToList();

    public async Task<EmailResult> RetryAsync(Guid id, CancellationToken ct = default)
    {
        var m = await db.Set<OutboxMessage>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (m is null || m.Status == OutboxStatus.Sent)
        {
            return EmailResult.Fail("email.not_found", "Message not found or already sent.");
        }

        (m.Status, m.Attempts, m.NextAttemptUtc) = (OutboxStatus.Pending, 0, clock.UtcNow.UtcDateTime);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new EmailResult(true, null, null, m.Id);
    }

    /// <summary>Queues a test message and tries it straight away, so a wrong server / password shows at once.</summary>
    public async Task<EmailResult> TestAsync(SendTestEmailRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var queued = await EnqueueAsync(new EmailMessage(r.To, "ERPPOS — test email", "This is a test message from ERPPOS. Email works.", SourceType: "test"), ct)
            .ConfigureAwait(false);
        if (!queued.Success)
        {
            return queued;
        }

        await SendDueAsync(ct).ConfigureAwait(false);
        var m = await db.Set<OutboxMessage>().AsNoTracking().FirstAsync(x => x.Id == queued.Id, ct).ConfigureAwait(false);
        return m.Status == OutboxStatus.Sent ? queued : EmailResult.Fail("email.send_failed", m.LastError ?? "The message could not be sent.");
    }
}
