using System.Reflection;
using ErpPos.Platform.Contracts;

namespace ErpPos.Platform.Hub;

/// <summary>Builds the current <see cref="ServerInfo"/> (addresses can change while running).</summary>
public sealed class ServerInfoProvider(ServerIdentity identity, HubOptions options, ErpPos.Identity.Application.IServerFingerprint fingerprint)
{
    private static readonly Assembly HubAssembly = typeof(ServerInfoProvider).Assembly;

    public ServerInfo Current() => new(
        identity.ServerId,
        identity.ServerName,
        HubAssembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? "ERPPOS",
        HubAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0",
        ApiRoutes.Version,
        options.Port,
        NetworkAddresses.LanIPv4(),
        fingerprint.Value);
}

/// <summary>Hub settings (appsettings.json section "Hub").</summary>
public sealed class HubOptions
{
    public int Port { get; set; } = Discovery.DefaultHubPort;

    /// <summary>Data folder; defaults to %ProgramData%\ErpPos\hub.</summary>
    public string? DataDirectory { get; set; }

    public string ResolvedDataDirectory => string.IsNullOrWhiteSpace(DataDirectory)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ErpPos", "hub")
        : DataDirectory;
}

/// <summary>The fingerprint of the Hub's HTTPS certificate (shown on the server card, checked at pairing).</summary>
public sealed record ServerFingerprint(string Value) : ErpPos.Identity.Application.IServerFingerprint;
