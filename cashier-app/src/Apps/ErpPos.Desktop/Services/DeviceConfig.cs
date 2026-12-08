using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ErpPos.Desktop.Services;

/// <summary>
/// This PC's settings: which server it uses, its device pairing and its UI language. Kept in
/// %LocalAppData%\ErpPos\desktop.json (moves to %ProgramData% with the installer, so all Windows users share it).
/// </summary>
public sealed class DeviceConfig
{
    public string? ServerAddress { get; set; }

    public Guid? ServerId { get; set; }

    public string Role { get; set; } = string.Empty;

    public string Language { get; set; } = "en";

    /// <summary>The screen this PC opens after login (<see cref="DeviceScreens"/>): a till or production screen goes straight in.</summary>
    public string Screen { get; set; } = DeviceScreens.Menu;

    /// <summary>Fingerprint of the server.s HTTPS certificate, pinned at pairing; any other server is refused.</summary>
    public string? ServerFingerprint { get; set; }

    /// <summary>This PC's ID on the server, after pairing.</summary>
    public Guid? DeviceId { get; set; }

    /// <summary>The device key, encrypted with Windows DPAPI (never stored in plain text).</summary>
    public string? ProtectedDeviceKey { get; set; }

    public Uri? ServerUri => ServerAddress is null ? null : new Uri(ServerAddress);

    public bool IsServerPc => Role is "Server" or "Standalone";
}

/// <summary>What a PC is used for (POS-LAN-PLAN.md §3, §5A).</summary>
public static class DeviceScreens
{
    /// <summary>The admin menu (server PC, back-office use).</summary>
    public const string Menu = "menu";

    public const string Retail = "retail";

    public const string Restaurant = "restaurant";

    /// <summary>Kitchen / bar production screen.</summary>
    public const string Production = "production";

    public static IReadOnlyList<string> All { get; } = [Menu, Retail, Restaurant, Production];
}

public sealed class DeviceConfigStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ERPPOS-device-key-v1");

    // ERPPOS_DESKTOP_DIR (development only): a separate settings folder, so a dev build can run next to
    // an installed copy without sharing its server and pairing.
    private readonly string _path = Path.Combine(
        Environment.GetEnvironmentVariable("ERPPOS_DESKTOP_DIR") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ErpPos"),
        "desktop.json");

    public DeviceConfig Current { get; private set; } = new();

    public bool IsPaired => Current.DeviceId is not null && Current.ProtectedDeviceKey is not null;

    public void Load()
    {
        if (File.Exists(_path))
        {
            Current = JsonSerializer.Deserialize<DeviceConfig>(File.ReadAllText(_path)) ?? new DeviceConfig();

            // PCs set up before HTTPS stored http://; the Hub now serves HTTPS only, on the same port.
            if (Current.ServerAddress?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true)
            {
                Current.ServerAddress = "https://" + Current.ServerAddress["http://".Length..];
                Save();
            }
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(Current, Json));
    }

    public void SetDevice(Guid deviceId, string deviceKey)
    {
        var protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(deviceKey), Entropy, DataProtectionScope.LocalMachine);
        Current.DeviceId = deviceId;
        Current.ProtectedDeviceKey = Convert.ToBase64String(protectedBytes);
        Save();
    }

    public string? GetDeviceKey()
    {
        if (Current.ProtectedDeviceKey is null)
        {
            return null;
        }

        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(Current.ProtectedDeviceKey), Entropy, DataProtectionScope.LocalMachine);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (CryptographicException)
        {
            return null; // copied from another PC: must pair again
        }
    }

    /// <summary>Forget the pairing (server revoked this PC, or moved to another server).</summary>
    public void ClearDevice()
    {
        Current.DeviceId = null;
        Current.ProtectedDeviceKey = null;
        Save();
    }
}
