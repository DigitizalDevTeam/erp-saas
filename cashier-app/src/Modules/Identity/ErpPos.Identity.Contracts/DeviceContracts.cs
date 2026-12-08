namespace ErpPos.Identity.Contracts;

public static class DeviceRoutes
{
    /// <summary>Admin, on the server: create a one-time pairing code.</summary>
    public const string PairingCode = "/api/v1/devices/pairing-code";

    /// <summary>A new PC: exchange the pairing code for its device key.</summary>
    public const string Pair = "/api/v1/devices/pair";

    /// <summary>The server PC's own app pairs itself (localhost only, no code).</summary>
    public const string PairLocal = "/api/v1/devices/pair-local";

    public const string List = "/api/v1/devices";

    /// <summary>Header names every paired PC sends.</summary>
    public const string DeviceIdHeader = "X-Device-Id";

    public const string DeviceKeyHeader = "X-Device-Key";
}

public sealed record PairingCodeResult(string Code, DateTimeOffset ExpiresAtUtc);

/// <param name="Kind">0 back office, 1 POS, 2 production screen.</param>
/// <param name="ServerProof">ServerTrust.PairingProof(code, fingerprint of the certificate the PC saw).</param>
public sealed record PairRequest(string Code, string DeviceName, string MachineName, int Kind, string? ServerProof = null);

public sealed record PairLocalRequest(string DeviceName, string MachineName);

/// <summary>The device key is returned once; the PC keeps it encrypted (Windows DPAPI).</summary>
public sealed record PairResult(bool Success, Guid? DeviceId, string? DeviceKey, string? ErrorCode);

public sealed record DeviceSummary(
    Guid Id, string Name, string MachineName, int Kind, DateTimeOffset PairedAtUtc,
    DateTimeOffset? LastSeenAtUtc, bool IsRevoked);
