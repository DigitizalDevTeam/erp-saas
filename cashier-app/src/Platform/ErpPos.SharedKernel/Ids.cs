namespace ErpPos.SharedKernel;

/// <summary>
/// Creates record IDs. All IDs are UUID version 7 (time-ordered), so they can be
/// created on any PC — including an offline POS till — without clashing, and they
/// still index well in MariaDB because new IDs sort after old ones.
/// </summary>
public static class Ids
{
    public static Guid New() => Guid.CreateVersion7();

    public static Guid New(DateTimeOffset timestamp) => Guid.CreateVersion7(timestamp);
}
