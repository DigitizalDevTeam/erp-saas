using ErpPos.SharedKernel;

namespace ErpPos.Identity.Domain;

/// <summary>A role (Admin, Manager, Cashier…). Permissions per role come in the permission catalogue.</summary>
public sealed class Role : Entity
{
    private Role()
    {
    }

    public Role(string code, string name, bool isSystem)
    {
        Code = code;
        Name = name;
        IsSystem = isSystem;
    }

    public string Code { get; private set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Seeded roles can be renamed and edited but not deleted.</summary>
    public bool IsSystem { get; private set; }
}

/// <summary>Seeded roles (LOGIN-POS-SECURITY §3.5), same as erp-saas restaurant roles plus Admin.</summary>
public static class SystemRoles
{
    public const string Admin = "admin";
    public const string Manager = "manager";
    public const string Cashier = "cashier";
    public const string Waiter = "waiter";
    public const string Kitchen = "kitchen";
    public const string Bar = "bar";

    public static IReadOnlyList<(string Code, string Name)> All { get; } =
    [
        (Admin, "Admin"),
        (Manager, "Manager"),
        (Cashier, "Cashier"),
        (Waiter, "Waiter"),
        (Kitchen, "Kitchen"),
        (Bar, "Bar"),
    ];
}

/// <summary>User ↔ role.</summary>
public sealed class UserRole
{
    public Guid UserId { get; set; }

    public Guid RoleId { get; set; }
}

/// <summary>
/// User ↔ branch access. Explicit only: no rows = no branch (erp-saas treated "no rows" as "all branches" — spec P14).
/// </summary>
public sealed class UserBranch
{
    public Guid UserId { get; set; }

    public Guid BranchId { get; set; }

    public bool IsDefault { get; set; }
}
