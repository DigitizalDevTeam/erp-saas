using ErpPos.SharedKernel;

namespace ErpPos.Identity.Domain;

/// <summary>
/// Admin recovery key (LOGIN-POS-SECURITY §3.3): shown once at setup, stored only as a hash.
/// Using it resets the admin PIN and issues a new key.
/// </summary>
public sealed class RecoveryKey : Entity
{
    private RecoveryKey()
    {
    }

    public RecoveryKey(string keyHash) => KeyHash = keyHash;

    [NotAudited]
    public string KeyHash { get; private set; } = string.Empty;

    public DateTime? UsedAtUtc { get; private set; }

    public bool IsUsed => UsedAtUtc is not null;

    public void MarkUsed(DateTime nowUtc) => UsedAtUtc = nowUtc;
}
