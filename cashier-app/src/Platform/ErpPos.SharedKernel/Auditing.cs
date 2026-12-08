namespace ErpPos.SharedKernel;

/// <summary>
/// Leaves a property out of the change audit: secrets (PIN / key hashes) and fields that change
/// all the time (last seen, failed attempts). A save that only touches such fields is not logged.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class NotAuditedAttribute : Attribute;

/// <summary>Marks an entity whose changes are never written to the audit (the audit itself, notifications).</summary>
#pragma warning disable CA1040 // marker interface: checked with "is", needs no members
public interface INotAudited;
#pragma warning restore CA1040
