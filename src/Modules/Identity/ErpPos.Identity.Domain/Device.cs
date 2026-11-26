using ErpPos.SharedKernel;

namespace ErpPos.Identity.Domain;

/// <summary>What a paired PC is used for (LOGIN-POS-SECURITY §3.6 iam_terminal).</summary>
public enum DeviceKind
{
    BackOffice = 0,
    Pos = 1,
    Production = 2,
}

/// <summary>
/// A PC paired with this server (PLAN §2.3 B). Only paired PCs can list users and log in;
/// revoking a device blocks it immediately. The device key is stored here only as a hash.
/// </summary>
public sealed class Device : Entity
{
    private Device()
    {
    }

    public Device(string name, string machineName, DeviceKind kind, string keyHash, DateTime nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
        MachineName = machineName;
        Kind = kind;
        KeyHash = keyHash;
        PairedAtUtc = nowUtc;
    }

    public string Name { get; set; } = string.Empty;

    /// <summary>Windows computer name at pairing time.</summary>
    public string MachineName { get; private set; } = string.Empty;

    public DeviceKind Kind { get; set; }

    /// <summary>The branch this terminal works in (set when it is first used for POS).</summary>
    public Guid? BranchId { get; set; }

    [NotAudited]
    public string KeyHash { get; private set; } = string.Empty;

    public DateTime PairedAtUtc { get; private set; }

    [NotAudited]
    public DateTime? LastSeenAtUtc { get; set; }

    public DateTime? RevokedAtUtc { get; private set; }

    /// <summary>Minutes of no activity before this PC locks back to the user tiles (§3.2).</summary>
    public int AutoLockMinutes { get; set; } = 15;

    public bool IsRevoked => RevokedAtUtc is not null;

    public void Revoke(DateTime nowUtc) => RevokedAtUtc ??= nowUtc;
}
