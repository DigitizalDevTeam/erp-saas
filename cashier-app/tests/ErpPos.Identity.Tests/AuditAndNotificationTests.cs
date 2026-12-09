using System.Text.Json;
using ErpPos.Identity.Application;
using ErpPos.Identity.Contracts;
using ErpPos.Identity.Domain;
using ErpPos.Identity.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Platform.Data.Platform;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Identity.Tests;

/// <summary>The audit trail (data changes + events) and the notification centre.</summary>
public sealed class AuditAndNotificationTests : IDisposable
{
    private static readonly Guid Branch = Guid.NewGuid();
    private readonly ErpPosDbContext _db;
    private readonly SecretHasher _hasher = new();
    private readonly TestActor _actor = new();
    private readonly RecordingPush _push = new();
    private readonly UserAdminService _users;
    private readonly PermissionService _permissions;
    private readonly Notifier _notifier;
    private readonly Guid _adminId;

    public AuditAndNotificationTests()
    {
        var clock = new SystemClock();
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(clock, _actor))
            .Options;
        _db = new ErpPosDbContext(options, [new IdentityModel(), new PlatformModel()]);
        var audit = new AuditLog(_db, _actor, clock);
        _notifier = new Notifier(_db, clock, new NotificationAudience(_db), _push);
        _permissions = new PermissionService(_db, _hasher, clock, audit);
        _users = new UserAdminService(_db, _hasher, clock, audit, _notifier);

        new IdentitySetupService(_db, _hasher).CreateFirstAdminAsync(Guid.NewGuid(), Branch, "Ana Admin", "2580", "pt").GetAwaiter().GetResult();
        _permissions.EnsureDefaultsAsync().GetAwaiter().GetResult();
        _adminId = _db.Set<User>().Single().Id;
        _actor.UserId = _adminId;
    }

    public void Dispose() => _db.Dispose();

    private List<AuditEntry> Trail() => [.. _db.Set<AuditEntry>().AsNoTracking().OrderBy(a => a.AtUtc)];

    private LoginService Login() => new(_db, _hasher, new FakeTokens(), new SystemClock(), _permissions,
        new AuditLog(_db, _actor, new SystemClock()), _notifier);

    [Fact]
    public async Task CreatingAUserIsAuditedWithoutThePinHash()
    {
        var result = await _users.CreateAsync(new SaveUserRequest("João Silva", SystemRoles.Cashier, [Branch], true, true, "pt", "4826"));

        var created = Trail().Single(a => a.Action == "created" && a.EntityId == result.Id);
        Assert.Equal("identity", created.Module);
        Assert.Equal(nameof(User), created.EntityType);
        Assert.Equal(_adminId, created.UserId);
        Assert.Contains("João Silva", created.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain("PinHash", created.Details, StringComparison.Ordinal);
        Assert.Contains(Trail(), a => a.Action == "user.access" && a.EntityId == result.Id);
    }

    [Fact]
    public async Task UpdatesRecordOldAndNewValues()
    {
        var id = (await _users.CreateAsync(new SaveUserRequest("João Silva", SystemRoles.Cashier, [Branch], true, true, "pt", "4826"))).Id!.Value;
        await _users.UpdateAsync(id, new SaveUserRequest("João Silva", SystemRoles.Cashier, [Branch], false, true, "pt", null));

        var updated = Trail().Single(a => a.Action == "updated" && a.EntityId == id);
        using var json = JsonDocument.Parse(updated.Details!);
        var isActive = json.RootElement.GetProperty("IsActive");
        Assert.True(isActive.GetProperty("from").GetBoolean());
        Assert.False(isActive.GetProperty("to").GetBoolean());
        Assert.Contains("IsActive", updated.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SavesThatOnlyTouchNoisyFieldsAreNotLogged()
    {
        var before = Trail().Count;
        var admin = await _db.Set<User>().SingleAsync(u => u.Id == _adminId);
        admin.RegisterSuccessfulLogin(DateTime.UtcNow);
        await _db.SaveChangesAsync();

        Assert.Equal(before, Trail().Count);
    }

    [Fact]
    public async Task WrongPinIsAuditedAgainstTheUserWhoTried()
    {
        _actor.UserId = null; // nobody is logged in on the login screen
        await Login().LoginAsync(new LoginRequest(_adminId, "9999"));

        var failed = Trail().Single(a => a.Action == "login.failed");
        Assert.Equal(_adminId, failed.UserId);
        Assert.Equal(_adminId, failed.EntityId);
    }

    [Fact]
    public async Task ErpSaasUsersSignInWithTheirPasswordOfflineAndTheHashIsNeverAudited()
    {
        var cashier = (await _users.CreateAsync(new SaveUserRequest("João Silva", SystemRoles.Cashier, [Branch], true, true, "pt", "4826"))).Id!.Value;
        var user = _db.Set<User>().Single(u => u.Id == cashier);
        user.Email = "joao@example.com";
        user.PasswordHash = "$2y$10$GY1uPYQBJ.OflqZ4qzFeIuUthk5K6VKhpvLM95Sek0kf1TSOPFEYa"; // bcrypt of "4321", as Laravel stores it
        await _db.SaveChangesAsync();
        _actor.UserId = null;

        Assert.Equal("password.wrong", (await Login().PasswordLoginAsync(new PasswordLoginRequest("joao@example.com", "1234"))).ErrorCode);
        Assert.Equal("password.wrong", (await Login().PasswordLoginAsync(new PasswordLoginRequest("nobody@example.com", "4321"))).ErrorCode);
        var ok = await Login().PasswordLoginAsync(new PasswordLoginRequest(" JOAO@example.com ", "4321"));
        Assert.True(ok.Success);
        Assert.Equal(cashier, ok.UserId);

        Assert.DoesNotContain(Trail(), a => a.Details?.Contains("PasswordHash", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task LockoutNotifiesTheUserManagers()
    {
        var cashier = (await _users.CreateAsync(new SaveUserRequest("João Silva", SystemRoles.Cashier, [Branch], true, true, "pt", "4826"))).Id!.Value;
        _actor.UserId = null;
        for (var i = 0; i < 5; i++)
        {
            await Login().LoginAsync(new LoginRequest(cashier, "9999"));
        }

        Assert.Contains(Trail(), a => a.Action == "login.locked" && a.EntityId == cashier);
        var note = Assert.Single(_db.Set<Notification>());
        Assert.Equal(_adminId, note.UserId); // the admin manages users; the cashier does not
        Assert.Equal("Notify_user_locked", note.Title);
        Assert.Equal("João Silva", note.Body);
        Assert.Contains(_adminId, Assert.Single(_push.Pushed));
    }

    [Fact]
    public async Task RolePermissionChangesAreAuditedWithTheDifference()
    {
        var manager = await _db.Set<Role>().SingleAsync(r => r.Code == SystemRoles.Manager);
        await _permissions.SaveRolePermissionsAsync(manager.Id, [new RolePermissionLevel("users.manage", PermissionMode.Direct)]);

        var entry = Trail().Single(a => a.Action == "role.permissions");
        Assert.Contains("users.manage", entry.Summary, StringComparison.Ordinal);
        Assert.Contains("Direct", entry.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InboxCountsAndMarksRead()
    {
        await _notifier.NotifyUsersAsync([_adminId], new NotificationMessage("test", "Notify_test", "1"));
        await _notifier.NotifyUsersAsync([_adminId], new NotificationMessage("test", "Notify_test", "2"));
        var inbox = new NotificationInbox(_db, new SystemClock());

        Assert.Equal(2, await inbox.UnreadCountAsync(_adminId));
        var first = (await inbox.ListAsync(_adminId, 10))[0];
        await inbox.MarkReadAsync(_adminId, first.Id);
        Assert.Equal(1, await inbox.UnreadCountAsync(_adminId));
        await inbox.MarkReadAsync(_adminId, null);
        Assert.Equal(0, await inbox.UnreadCountAsync(_adminId));
        Assert.DoesNotContain(Trail(), a => a.EntityType == nameof(Notification));
    }

    [Fact]
    public async Task AuditSearchFiltersAndNamesUsers()
    {
        await _users.CreateAsync(new SaveUserRequest("João Silva", SystemRoles.Cashier, [Branch], true, true, "pt", "4826"));
        var query = new AuditQuery(_db);

        var page = await query.SearchAsync(new ErpPos.Platform.Contracts.AuditFilter(null, null, null, "identity", "João", null),
            ids => Task.FromResult<IReadOnlyDictionary<Guid, string>>(ids.ToDictionary(i => i, _ => "Ana Admin")));

        Assert.NotEmpty(page.Items);
        Assert.All(page.Items, i => Assert.Contains("João", i.Summary, StringComparison.Ordinal));
        Assert.All(page.Items, i => Assert.Equal("Ana Admin", i.UserName));
    }

    private sealed class TestActor : ICurrentActor
    {
        public Guid? UserId { get; set; }

        public Guid? DeviceId => null;
    }

    private sealed class RecordingPush : ILivePush
    {
        public List<IReadOnlyCollection<Guid>> Pushed { get; } = [];

        public Task NotifyUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
        {
            Pushed.Add(userIds);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTokens : ITokenIssuer
    {
        public (string Token, DateTimeOffset ExpiresAtUtc) Issue(Guid userId, string displayName, IReadOnlyList<string> roles) =>
            ("token", DateTimeOffset.UtcNow.AddHours(1));
    }
}
