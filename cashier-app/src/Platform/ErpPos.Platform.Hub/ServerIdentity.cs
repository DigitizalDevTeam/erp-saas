using System.Text.Json;
using ErpPos.SharedKernel;

namespace ErpPos.Platform.Hub;

/// <summary>
/// The server's stable identity, created once and kept in
/// %ProgramData%\ErpPos\hub\server.json. Clients remember this ID, so they find
/// the server again by discovery even after its IP address changes.
/// </summary>
public sealed class ServerIdentity
{
    public Guid ServerId { get; init; }

    public string ServerName { get; init; } = Environment.MachineName;

    public static ServerIdentity LoadOrCreate(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        Directory.CreateDirectory(dataDirectory);
        var path = Path.Combine(dataDirectory, "server.json");

        if (File.Exists(path))
        {
            var existing = JsonSerializer.Deserialize<ServerIdentity>(File.ReadAllText(path));
            if (existing is not null && existing.ServerId != Guid.Empty)
            {
                return existing;
            }
        }

        var created = new ServerIdentity { ServerId = Ids.New(), ServerName = Environment.MachineName };
        File.WriteAllText(path, JsonSerializer.Serialize(created));
        return created;
    }
}
