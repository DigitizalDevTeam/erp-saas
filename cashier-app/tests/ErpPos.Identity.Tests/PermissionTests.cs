using ErpPos.Identity.Application;
using ErpPos.Identity.Contracts;
using ErpPos.Identity.Domain;
using ErpPos.Identity.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Identity.Tests;

public sealed class PermissionTests : IDisposable
{
    private static readonly Guid Branch = Guid.NewGuid();
    private readonly ErpPosDbContext _db;
    private readonly PermissionService _permissions;
    private readonly UserAdminService _users;
    private readonly Guid _adminId;
    private readonly Guid _cashierId;
    private readonly Guid _managerId;

    public PermissionTests()
    {
        var options = new DbContextOptionsBuilder<ErpPosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditInterceptor(new SystemClock(), new SystemActor()))
            .Options;
        _db = new ErpPosDbContext(options, [new IdentityModel()]);
        var hasher = new SecretHasher();
        _permissions = new PermissionService(_db, hasher, new SystemClock());
        _users = new UserAdminService(_db, hasher, new SystemClock());

        new IdentitySetupService(_db, hasher).CreateFirstAdminAsync(Guid.NewGuid(), Branch, "Ana Admin", "2580", "pt").GetAwaiter().GetResult();
        _permissions.EnsureDefaultsAsync().GetAwaiter().GetResult();
        _adminId = _db.Set<User>().Single().Id;
        _cashierId = Create("Joao Silva", SystemRoles.Cashier, "4826");
        _managerId = Create("Rosa M", SystemRoles.Manager, "3917");
    }

    public void Dispose() => _db.Dispose();

    private Guid Create(string name, string role, string pin)
    {
        var id = _users.CreateAsync(new SaveUserRequest(name, role, [Branch], true, true, "pt", pin)).GetAwaiter().GetResult().Id!.Value;
        _users.ChangeOwnPinAsync(id, pin).GetAwaiter().GetResult();
        return id;
    }

    [Fact]
    public async Task DefaultsFollowTheSpec()
    {
        Assert.Equal(PermissionMode.Direct, await _permissions.GetModeAsync(_adminId, "pos.line.delete_sent"));
        Assert.Equal(PermissionMode.WithApproval, await _permissions.GetModeAsync(_cashierId, "pos.line.void"));
        Assert.Equal(PermissionMode.None, await _permissions.GetModeAsync(_cashierId, "pos.line.delete_sent"));
        Assert.Equal(PermissionMode.Direct, await _permissions.GetModeAsync(_managerId, "pos.line.void"));
        Assert.Equal(PermissionMode.None, await _permissions.GetModeAsync(_cashierId, "users.manage"));
    }

    [Fact]
    public async Task CashierCanVoidOnlyWithAManagerApproval()
    {
        Assert.False(await _permissions.AuthorizeActionAsync(_cashierId, "pos.line.void", null));

        var approval = await _permissions.ApproveAsync(
            new ApprovalRequest("pos.line.void", "pos_line", Guid.NewGuid(), "Customer changed mind", _managerId, "3917"), _cashierId);
        Assert.True(approval.Success);

        var stored = await _db.Set<Approval>().SingleAsync();
        Assert.Equal(_managerId, stored.ApprovedBy); // the approver is recorded
        Assert.Equal(_cashierId, stored.RequestedBy);

        Assert.True(await _permissions.AuthorizeActionAsync(_cashierId, "pos.line.void", approval.ApprovalId));
        Assert.False(await _permissions.AuthorizeActionAsync(_cashierId, "pos.line.void", approval.ApprovalId)); // used once
    }

    [Fact]
    public async Task ApprovalIsOnlyForTheApprovedAction()
    {
        var approval = await _permissions.ApproveAsync(new ApprovalRequest("pos.line.void", null, null, null, _managerId, "3917"), _cashierId);
        Assert.False(await _permissions.AuthorizeActionAsync(_cashierId, "pos.order.cancel", approval.ApprovalId));
    }

    [Fact]
    public async Task CashierCannotApproveAndWrongPinIsRefused()
    {
        Assert.Equal("approval.not_allowed",
            (await _permissions.ApproveAsync(new ApprovalRequest("pos.line.void", null, null, null, _cashierId, "4826"), _cashierId)).ErrorCode);
        Assert.Equal("pin.wrong",
            (await _permissions.ApproveAsync(new ApprovalRequest("pos.line.void", null, null, null, _managerId, "0000"), _cashierId)).ErrorCode);
    }

    [Fact]
    public async Task OnlyAdminsAndManagersAreListedAsApprovers()
    {
        var approvers = await _permissions.ListApproversAsync("pos.line.void");
        Assert.Equal(["Ana Admin", "Rosa M"], approvers.Select(a => a.DisplayName).ToArray());
    }

    [Fact]
    public async Task AdminRoleCannotBeEdited()
    {
        var adminRole = await _db.Set<Role>().SingleAsync(r => r.Code == SystemRoles.Admin);
        var result = await _permissions.SaveRolePermissionsAsync(adminRole.Id, [new RolePermissionLevel("users.manage", PermissionMode.None)]);
        Assert.Equal("role.admin_fixed", result.ErrorCode);
    }

    [Fact]
    public async Task OpeningDeleteSentToManagersWithApprovalWorks()
    {
        var cashierRole = await _db.Set<Role>().SingleAsync(r => r.Code == SystemRoles.Cashier);
        await _permissions.SaveRolePermissionsAsync(cashierRole.Id, [new RolePermissionLevel("pos.line.delete_sent", PermissionMode.WithApproval)]);
        Assert.Equal(PermissionMode.WithApproval, await _permissions.GetModeAsync(_cashierId, "pos.line.delete_sent"));
    }
}
