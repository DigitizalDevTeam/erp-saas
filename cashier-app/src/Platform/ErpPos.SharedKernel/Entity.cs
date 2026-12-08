namespace ErpPos.SharedKernel;

/// <summary>
/// Base class for every stored record (PLAN §3.1).
/// Audit columns are filled by the data layer, never by business code.
/// </summary>
public abstract class Entity
{
    protected Entity() => Id = Ids.New();

    public Guid Id { get; protected set; }

    /// <summary>One value per installation today; kept for cloud multi-company (PLAN §3.8).</summary>
    public Guid CompanyId { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public Guid? UpdatedBy { get; set; }

    /// <summary>The PC (paired device) that made the last change.</summary>
    public Guid? DeviceId { get; set; }

    /// <summary>Optimistic-concurrency token: a second save of a stale copy is refused.</summary>
    public long Version { get; set; }

    /// <summary>Soft delete for master data that documents still reference.</summary>
    public bool IsDeleted { get; set; }
}
