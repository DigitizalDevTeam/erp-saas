namespace ErpPos.Platform.Data;

/// <summary>
/// Files kept on the server (logos, attachments, photos — PLAN §3.6), in the Hub data folder.
/// Names are simple file names; no paths from clients are ever used.
/// </summary>
public sealed class FileStore(string root)
{
    public string Root { get; } = root;

    public bool Exists(string name) => File.Exists(PathOf(name));

    public async Task WriteAsync(string name, byte[] bytes, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Root);
        await File.WriteAllBytesAsync(PathOf(name), bytes, ct).ConfigureAwait(false);
    }

    public Task<byte[]> ReadAsync(string name, CancellationToken ct = default) => File.ReadAllBytesAsync(PathOf(name), ct);

    private string PathOf(string name)
    {
        var safe = Path.GetFileName(name);
        if (string.IsNullOrEmpty(safe) || safe != name)
        {
            throw new ArgumentException("Invalid file name.", nameof(name));
        }

        return Path.Combine(Root, safe);
    }
}
