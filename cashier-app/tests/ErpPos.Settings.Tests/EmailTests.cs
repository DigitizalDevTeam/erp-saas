using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.Settings.Domain;
using ErpPos.Settings.Infrastructure;
using ErpPos.SharedKernel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Settings.Tests;

/// <summary>Hub email outbox: settings with an encrypted password, queue, send, retry with back-off.</summary>
public sealed class EmailTests : IDisposable
{
    private readonly ErpPosDbContext _db;
    private readonly FakeTransport _transport = new();
    private readonly EmailService _email;
    private readonly MovableClock _clock = new();

    public EmailTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        _db = new ErpPosDbContext(options, [new SettingsModel()]);
        _email = new EmailService(_db, new EphemeralDataProtectionProvider(), _transport, _clock);
    }

    public void Dispose() => _db.Dispose();

    private sealed class FakeTransport : IMailTransport
    {
        public List<(OutboxMessage Message, string? Password)> Sent { get; } = [];

        public bool Fail { get; set; }

        public Task SendAsync(EmailSettings settings, string? password, OutboxMessage message, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new System.Net.Mail.SmtpException("Mailbox unavailable");
            }

            Sent.Add((message, password));
            return Task.CompletedTask;
        }
    }

    private sealed class MovableClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }

    [Fact]
    public async Task NothingIsQueuedUntilEmailIsSetUp()
    {
        Assert.Equal("email.disabled", (await _email.EnqueueAsync(new EmailMessage("a@b.co", "Hi", "Body"))).ErrorCode);
        Assert.Equal("email.settings", (await _email.SaveSettingsAsync(new SaveEmailSettingsRequest(null, 587, true, null, null, "x", null, true))).ErrorCode);
    }

    [Fact]
    public async Task ThePasswordIsStoredEncryptedAndUsedToSend()
    {
        Assert.True((await _email.SaveSettingsAsync(new SaveEmailSettingsRequest("smtp.mail.co", 587, true, "loja@mail.co", "S3cret!", "loja@mail.co", "Loja", true))).Success);
        var stored = await _db.Set<EmailSettings>().AsNoTracking().SingleAsync();
        Assert.NotEqual("S3cret!", stored.ProtectedPassword);
        Assert.True((await _email.GetSettingsAsync()).HasPassword);

        // Saving again without a password keeps it.
        Assert.True((await _email.SaveSettingsAsync(new SaveEmailSettingsRequest("smtp.mail.co", 465, true, "loja@mail.co", null, "loja@mail.co", "Loja", true))).Success);
        Assert.Equal("email.address", (await _email.EnqueueAsync(new EmailMessage("not an address", "Hi", "Body"))).ErrorCode);
        Assert.True((await _email.EnqueueAsync(new EmailMessage("cliente@mail.co", "FT1", "Segue a fatura", "FT1.pdf", [1, 2, 3], "sal_doc", Guid.NewGuid()))).Success);
        Assert.Equal(1, await _email.SendDueAsync());
        var (message, password) = Assert.Single(_transport.Sent);
        Assert.Equal(("S3cret!", "FT1.pdf"), (password, message.AttachmentName));
        Assert.Equal(1, (await _email.OutboxAsync(null))[0].Status);
    }

    [Fact]
    public async Task AFailedSendIsRetriedLaterThenMarkedFailed()
    {
        await _email.SaveSettingsAsync(new SaveEmailSettingsRequest("smtp.mail.co", 587, true, null, null, "loja@mail.co", null, true));
        await _email.EnqueueAsync(new EmailMessage("cliente@mail.co", "FT1", "Body"));
        _transport.Fail = true;
        Assert.Equal(0, await _email.SendDueAsync());
        Assert.Equal(0, await _email.SendDueAsync()); // not due again yet (1 minute back-off)
        for (var i = 0; i < 6; i++)
        {
            _clock.UtcNow = _clock.UtcNow.AddHours(2);
            await _email.SendDueAsync();
        }

        var row = (await _email.OutboxAsync(null)).Single();
        Assert.Equal((2, "Mailbox unavailable"), (row.Status, row.LastError));

        // Retried by hand once the server works again.
        _transport.Fail = false;
        Assert.True((await _email.RetryAsync(row.Id)).Success);
        Assert.Equal(1, await _email.SendDueAsync());
        Assert.Equal("email.not_found", (await _email.RetryAsync(row.Id)).ErrorCode);
    }
}
