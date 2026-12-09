using ErpPos.SharedKernel;

namespace ErpPos.Identity.Domain;

/// <summary>Role ↔ permission with a level (0 none, 1 with approval, 2 direct).</summary>
public sealed class RolePermissionGrant
{
    public Guid RoleId { get; set; }

    public string PermissionCode { get; set; } = string.Empty;

    public int Mode { get; set; }
}

/// <summary>
/// A recorded manager approval (LOGIN-POS-SECURITY §3.4): who asked, who approved, for what and why.
/// Used once by the action it was given for, within a few minutes.
/// </summary>
public sealed class Approval : Entity
{
    public static readonly TimeSpan Validity = TimeSpan.FromMinutes(5);

    private Approval()
    {
    }

    public Approval(string actionCode, string? targetType, Guid? targetId, string? reason, Guid? requestedBy, Guid approvedBy, DateTime nowUtc)
    {
        ActionCode = actionCode;
        TargetType = targetType;
        TargetId = targetId;
        Reason = reason;
        RequestedBy = requestedBy;
        ApprovedBy = approvedBy;
        ApprovedAtUtc = nowUtc;
    }

    public string ActionCode { get; private set; } = string.Empty;

    public string? TargetType { get; private set; }

    public Guid? TargetId { get; private set; }

    public string? Reason { get; private set; }

    public Guid? RequestedBy { get; private set; }

    public Guid ApprovedBy { get; private set; }

    public DateTime ApprovedAtUtc { get; private set; }

    public DateTime? UsedAtUtc { get; private set; }

    /// <summary>Marks the approval as used by its action. False if it is for another action, used, or expired.</summary>
    public bool TryUse(string actionCode, DateTime nowUtc)
    {
        if (UsedAtUtc is not null || ActionCode != actionCode || nowUtc - ApprovedAtUtc > Validity)
        {
            return false;
        }

        UsedAtUtc = nowUtc;
        return true;
    }
}

/// <summary>
/// The permission catalogue of the modules built so far, with default levels per seeded role
/// (LOGIN-POS-SECURITY §3.5). Modules add their own codes as they are built.
/// </summary>
public static class PermissionCatalogue
{
    private const int No = 0;
    private const int Ask = 1;
    private const int Yes = 2;

    /// <summary>(code, module, sensitive, defaults for manager / cashier / waiter / kitchen / bar). Admin always has everything.</summary>
    public static IReadOnlyList<(string Code, string Module, bool Sensitive, int Manager, int Cashier, int Waiter, int Kitchen, int Bar)> All { get; } =
    [
        ("users.manage", "admin", false, No, No, No, No, No),
        ("roles.manage", "admin", false, No, No, No, No, No),
        ("devices.manage", "admin", false, No, No, No, No, No),
        ("settings.manage", "admin", false, No, No, No, No, No),
        ("audit.view", "admin", false, Yes, No, No, No, No),
        ("hrm.employees.view", "hrm", false, Yes, No, No, No, No),
        ("hrm.employees.manage", "hrm", false, Yes, No, No, No, No),
        ("hrm.setup.manage", "hrm", false, No, No, No, No, No),
        ("hrm.payroll.view", "hrm", false, No, No, No, No, No),
        ("hrm.payroll.manage", "hrm", false, No, No, No, No, No),
        ("hrm.payroll.approve", "hrm", true, No, No, No, No, No),
        ("hrm.time.view", "hrm", false, Yes, No, No, No, No),
        ("hrm.time.manage", "hrm", false, Yes, No, No, No, No),
        ("hrm.leave.approve", "hrm", true, Yes, No, No, No, No),
        ("backup.manage", "admin", false, No, No, No, No, No),
        ("inventory.products.view", "inventory", false, Yes, Yes, Yes, Yes, Yes),
        ("inventory.products.manage", "inventory", false, Yes, No, No, No, No),
        ("inventory.setup.manage", "inventory", false, No, No, No, No, No),
        ("inventory.stock.view", "inventory", false, Yes, Yes, Yes, Yes, Yes),
        ("inventory.stock.receive", "inventory", false, Yes, No, No, No, No),
        ("inventory.stock.adjust", "inventory", true, Yes, Ask, No, No, No),
        ("inventory.stock.transfer", "inventory", false, Yes, No, No, No, No),
        ("inventory.stock.count", "inventory", false, Yes, Yes, No, No, No),

        ("customers.view", "sales", false, Yes, Yes, Yes, No, No),
        ("customers.manage", "sales", false, Yes, Yes, No, No, No),
        ("sales.setup.manage", "sales", false, Yes, No, No, No, No),

        ("pos.sell", "pos", false, Yes, Yes, Yes, No, Yes),
        ("pos.line.remove_unsent", "pos", false, Yes, Yes, Yes, No, No),
        ("pos.line.void", "pos", true, Yes, Ask, Ask, No, No),
        ("pos.line.delete_sent", "pos", true, Ask, No, No, No, No),
        ("pos.order.cancel", "pos", true, Yes, Ask, Ask, No, No),
        ("pos.discount.over_limit", "pos", true, Yes, Ask, Ask, No, No),
        ("pos.price.override", "pos", true, Yes, Ask, Ask, No, No),
        ("pos.doctype.change", "pos", true, Yes, Ask, No, No, No),
        ("pos.credit.over_limit", "pos", true, Ask, No, No, No, No),
        ("pos.stock.negative", "pos", true, Yes, Ask, Ask, No, No),
        ("pos.refund", "pos", true, Yes, Ask, No, No, No),
        ("pos.table.reopen", "pos", true, Yes, No, No, No, No),
        ("pos.table.transfer", "pos", false, Yes, Yes, Yes, No, No),
        ("pos.table.others", "pos", true, Yes, Yes, Ask, No, No),
        // erp-saas parity: the waiter has no Pay button; credit needs "give pos credit"; closing a table
        // (emergency) and moving tables between waiter shifts are for cashier ("pos restaurant full") / manager.
        ("pos.pay", "pos", false, Yes, Yes, No, No, Yes),
        ("pos.payment.credit", "pos", true, Yes, Ask, No, No, No),
        ("pos.table.close", "pos", true, Yes, Yes, No, No, No),
        ("pos.table.reassign", "pos", false, Yes, Yes, No, No, No),
        ("pos.cash.movement", "pos", false, Yes, Yes, No, No, No),
        ("pos.drawer.open", "pos", true, Yes, Ask, No, No, No),
        ("pos.shift.close", "pos", false, Yes, Yes, No, No, No),
        ("pos.day.close", "pos", false, Yes, No, No, No, No),
        ("pos.receipt.reprint", "pos", false, Yes, Yes, Yes, No, No),
        ("production.screen", "production", false, Yes, No, No, Yes, Yes),
        ("kitchen.production", "production", false, Yes, No, No, Yes, No),

        ("treasury.view", "treasury", false, Yes, No, No, No, No),
        ("treasury.manage", "treasury", false, No, No, No, No, No),
        ("treasury.approve", "treasury", false, No, No, No, No, No),

        ("accounting.view", "accounting", false, Yes, No, No, No, No),
        ("accounting.manage", "accounting", false, No, No, No, No, No),
        ("accounting.journal", "accounting", false, No, No, No, No, No),
        ("accounting.close", "accounting", false, No, No, No, No, No),
        ("accounting.period_override", "accounting", false, No, No, No, No, No),

        ("assets.view", "assets", false, Yes, No, No, No, No),
        ("assets.manage", "assets", false, No, No, No, No, No),
        ("budgets.approve", "accounting", false, No, No, No, No, No),

        ("purchases.view", "purchases", false, Yes, No, No, No, No),
        ("purchases.manage", "purchases", false, Yes, No, No, No, No),
        ("purchases.pay", "purchases", false, No, No, No, No, No),

        ("sales.view", "sales", false, Yes, No, No, No, No),
        ("sales.manage", "sales", false, Yes, No, No, No, No),
        ("sales.receive", "sales", false, Yes, No, No, No, No),
    ];

    public static int DefaultFor(string roleCode, string permissionCode)
    {
        if (roleCode == SystemRoles.Admin)
        {
            return Yes;
        }

        var p = All.FirstOrDefault(x => x.Code == permissionCode);
        return roleCode switch
        {
            SystemRoles.Manager => p.Manager,
            SystemRoles.Cashier => p.Cashier,
            SystemRoles.Waiter => p.Waiter,
            SystemRoles.Kitchen => p.Kitchen,
            SystemRoles.Bar => p.Bar,
            _ => No,
        };
    }
}
