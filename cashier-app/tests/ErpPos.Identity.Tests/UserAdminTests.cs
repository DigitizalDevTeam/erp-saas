using ErpPos.Identity.Application;
using ErpPos.Identity.Contracts;
using ErpPos.Identity.Domain;
using ErpPos.Identity.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Identity.Tests;

public sealed class UserAdminTests : IDisposable
{
    private static readonly Guid Branch = Guid.NewGuid();
    private readonly ErpPosDbContext _db;
    private readonly SecretHasher _hasher = new();
    private readonly UserAdminService _users;
    private readonly Guid _adminId;
    private readonly string _recoveryKey;

    public UserAdminTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new IdentityModel()]);
        _users = new UserAdminService(_db, _hasher, new SystemClock());

        var setup = new IdentitySetupService(_db, _hasher);
        _recoveryKey = setup.CreateFirstAdminAsync(Guid.NewGuid(), Branch, "Ana Admin", "2580", "pt").GetAwaiter().GetResult();
        _adminId = _db.Set<User>().Single().Id;
    }

    public void Dispose() => _db.Dispose();

    private static SaveUserRequest Request(string name, string role, string? pin, bool active = true) =>
        new(name, role, [Branch], active, ShowOnLogin: true, "pt", pin);

    [Fact]
    public async Task NewUserGetsTemporaryPinAndMustChangeIt()
    {
        var result = await _users.CreateAsync(Request("João Silva", SystemRoles.Cashier, "4826"));

        Assert.True(result.Success);
        var user = await _db.Set<User>().SingleAsync(u => u.Id == result.Id);
        Assert.True(user.MustChangePin);
        Assert.True(_hasher.Verify(user.PinHash, "4826"));
    }

    [Theory]
    [InlineData(null, "pin.format")]
    [InlineData("1111", "pin.trivial")]
    public async Task NewUserNeedsAGoodTemporaryPin(string? pin, string error)
    {
        var result = await _users.CreateAsync(Request("João Silva", SystemRoles.Cashier, pin));
        Assert.Equal(error, result.ErrorCode);
    }

    [Fact]
    public async Task NewUserNeedsABranch()
    {
        var result = await _users.CreateAsync(new SaveUserRequest("João", SystemRoles.Cashier, [], true, true, "pt", "4826"));
        Assert.Equal("user.branches", result.ErrorCode);
    }

    [Fact]
    public async Task LastAdminCannotBeDeactivatedOrDemoted()
    {
        Assert.Equal("user.last_admin", (await _users.UpdateAsync(_adminId, Request("Ana Admin", SystemRoles.Admin, null, active: false))).ErrorCode);
        Assert.Equal("user.last_admin", (await _users.UpdateAsync(_adminId, Request("Ana Admin", SystemRoles.Manager, null))).ErrorCode);
    }

    [Fact]
    public async Task AdminCanBeDemotedWhenAnotherAdminExists()
    {
        await _users.CreateAsync(Request("Rosa M", SystemRoles.Admin, "4826"));
        var result = await _users.UpdateAsync(_adminId, Request("Ana Admin", SystemRoles.Manager, null));
        Assert.True(result.Success);
    }

    [Fact]
    public async Task RecoveryKeyResetsAdminPinOnceAndIssuesANewKey()
    {
        var first = await _users.RecoverAdminAsync(new RecoverAdminRequest(_adminId, _recoveryKey.ToLowerInvariant(), "3917"));
        Assert.True(first.Success);
        Assert.NotNull(first.NewRecoveryKey);
        Assert.NotEqual(_recoveryKey, first.NewRecoveryKey);
        Assert.True(_hasher.Verify((await _db.Set<User>().SingleAsync(u => u.Id == _adminId)).PinHash, "3917"));

        // The used key no longer works; the new one does.
        Assert.Equal("recover.wrong_key", (await _users.RecoverAdminAsync(new RecoverAdminRequest(_adminId, _recoveryKey, "4826"))).ErrorCode);
        Assert.True((await _users.RecoverAdminAsync(new RecoverAdminRequest(_adminId, first.NewRecoveryKey!, "4826"))).Success);
    }

    [Fact]
    public async Task RecoveryIsOnlyForAdmins()
    {
        var cashier = await _users.CreateAsync(Request("João Silva", SystemRoles.Cashier, "4826"));
        var result = await _users.RecoverAdminAsync(new RecoverAdminRequest(cashier.Id!.Value, _recoveryKey, "3917"));
        Assert.Equal("recover.not_admin", result.ErrorCode);
    }

    [Fact]
    public async Task ChangingOwnPinClearsMustChange()
    {
        var created = await _users.CreateAsync(Request("João Silva", SystemRoles.Cashier, "4826"));
        var result = await _users.ChangeOwnPinAsync(created.Id!.Value, "3917");
        Assert.True(result.Success);
        Assert.False((await _db.Set<User>().SingleAsync(u => u.Id == created.Id)).MustChangePin);
    }
}
