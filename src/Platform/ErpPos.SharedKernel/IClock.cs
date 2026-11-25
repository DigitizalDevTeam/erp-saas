namespace ErpPos.SharedKernel;

/// <summary>Time source. Business code never calls DateTime.Now directly, so tests can fix the time.</summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
