using System.IO;
using System.Text.Json;

namespace ErpPos.Desktop.Services;

/// <summary>
/// This PC's settings: which server it uses and its UI language. Kept in
/// %LocalAppData%\ErpPos\desktop.json (moves to %ProgramData% with the installer, so all Windows users share it).
/// </summary>
public sealed class DeviceConfig
{
    public string? ServerAddress { get; set; }

    public Guid? ServerId { get; set; }

    public string Role { get; set; } = string.Empty;

    public string Language { get; set; } = "pt";

    public Uri? ServerUri => ServerAddress is null ? null : new Uri(ServerAddress);
}

public sealed class DeviceConfigStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ErpPos", "desktop.json");

    public DeviceConfig Current { get; private set; } = new();

    public void Load()
    {
        if (File.Exists(_path))
        {
            Current = JsonSerializer.Deserialize<DeviceConfig>(File.ReadAllText(_path)) ?? new DeviceConfig();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(Current, Json));
    }
}
