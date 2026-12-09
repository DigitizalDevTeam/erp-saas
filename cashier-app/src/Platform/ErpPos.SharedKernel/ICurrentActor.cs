namespace ErpPos.SharedKernel;

/// <summary>Who is acting right now (logged-in user + paired PC). Filled from the request token in the Hub.</summary>
public interface ICurrentActor
{
    Guid? UserId { get; }

    Guid? DeviceId { get; }
}

/// <summary>Used for setup, migrations and background jobs, where no user is logged in.</summary>
public sealed class SystemActor : ICurrentActor
{
    public Guid? UserId => null;

    public Guid? DeviceId => null;
}
