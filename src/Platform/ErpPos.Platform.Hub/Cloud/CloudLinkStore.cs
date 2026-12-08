using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ErpPos.Platform.Contracts;

namespace ErpPos.Platform.Hub.Cloud;

/// <summary>What the Server PC keeps about its ERP SaaS pairing (cloud.json in the Hub data folder).</summary>
public sealed class CloudLinkState
{
    public string BaseUrl { get; set; } = string.Empty;

    public long HubId { get; set; }

    public long CompanyId { get; set; }

    public string CompanyName { get; set; } = string.Empty;

    public List<CloudBranchDto> Branches { get; set; } = [];

    /// <summary>The Hub token, encrypted with Windows DPAPI (this machine only).</summary>
    public string ProtectedToken { get; set; } = string.Empty;

    public DateTime PairedAtUtc { get; set; }
}

/// <summary>
/// Reads and writes cloud.json. The ERP SaaS token never sits in plain text on disk: it is encrypted
/// with DPAPI (LocalMachine scope, so the Windows service account can read it).
/// </summary>
public sealed class CloudLinkStore(HubOptions options)
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ERPSAAS-cloud-token-v1");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly Lock _lock = new();
    private CloudLinkState? _cached;
    private bool _loaded;

    private string FilePath => Path.Combine(options.ResolvedDataDirectory, "cloud.json");

    public CloudLinkState? Current
    {
        get
        {
            lock (_lock)
            {
                if (!_loaded)
                {
                    _cached = File.Exists(FilePath) ? JsonSerializer.Deserialize<CloudLinkState>(File.ReadAllText(FilePath)) : null;
                    _loaded = true;
                }

                return _cached;
            }
        }
    }

    public string? Token
    {
        get
        {
            var state = Current;
            if (state is null || string.IsNullOrEmpty(state.ProtectedToken))
            {
                return null;
            }

            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(state.ProtectedToken), Entropy, DataProtectionScope.LocalMachine));
            }
            catch (CryptographicException)
            {
                return null; // copied from another PC: pair again
            }
        }
    }

    public void Save(CloudLinkState state, string token)
    {
        state.ProtectedToken = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.LocalMachine));
        lock (_lock)
        {
            Directory.CreateDirectory(options.ResolvedDataDirectory);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, Json));
            File.Move(temp, FilePath, overwrite: true);
            (_cached, _loaded) = (state, true);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            if (File.Exists(FilePath))
            {
                File.Delete(FilePath);
            }

            (_cached, _loaded) = (null, true);
        }
    }
}
