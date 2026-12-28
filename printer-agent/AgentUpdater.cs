using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace PosPrinterAgent;

/// <summary>Update offered by the ERP in the heartbeat (agent 1.4.0+).</summary>
public sealed class AgentUpdateInfo
{
    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("sha256")]
    public string? Sha256 { get; set; }

    [JsonPropertyName("size")]
    public long Size { get; set; }
}

/// <summary>
/// Downloads the new installer, checks it (size + SHA-256 from the ERP), then installs it with
/// msiexec and starts the agent again. The agent is installed for all users (Program Files), so
/// Windows asks once for permission (UAC "Yes"); when that is refused, the old agent starts again.
/// </summary>
internal static class AgentUpdater
{
    private static readonly HttpClient Download = new() { Timeout = TimeSpan.FromMinutes(15) };

    public static bool IsNewer(string? offered, string current)
    {
        return System.Version.TryParse(Clean(offered), out var a)
               && System.Version.TryParse(Clean(current), out var b)
               && a > b;
    }

    private static string Clean(string? v)
    {
        var s = (v ?? "").Trim().TrimStart('v', 'V');
        var plus = s.IndexOfAny(new[] { '+', '-', ' ' });
        return plus > 0 ? s[..plus] : s;
    }

    public static bool IsValid(AgentUpdateInfo? info)
    {
        return info != null
               && !string.IsNullOrWhiteSpace(info.Version)
               && Uri.TryCreate(info.Url, UriKind.Absolute, out var u)
               && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)
               && !string.IsNullOrWhiteSpace(info.Sha256)
               && info.Size > 0;
    }

    /// <summary>Downloads to %TEMP% and returns the checked file; throws when it does not match.</summary>
    public static async Task<string> DownloadAsync(AgentUpdateInfo info, IProgress<int>? progress, CancellationToken ct)
    {
        var dir = Path.Combine(Path.GetTempPath(), "PosPrinterAgent-Update");
        Directory.CreateDirectory(dir);
        var safeVersion = new string((info.Version ?? "new").Where(c => char.IsLetterOrDigit(c) || c == '.').ToArray());
        var file = Path.Combine(dir, $"PosPrinterAgent-Setup-{safeVersion}.msi");
        var part = file + ".part";

        using (var res = await Download.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            res.EnsureSuccessStatusCode();
            await using var src = await res.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(part);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            var lastPct = -1;
            while ((read = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                var pct = (int)(done * 100 / Math.Max(1, info.Size));
                if (pct != lastPct)
                {
                    lastPct = pct;
                    progress?.Report(Math.Min(100, pct));
                }
            }
        }

        var size = new FileInfo(part).Length;
        string sha;
        await using (var fs = File.OpenRead(part))
        {
            sha = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
        }

        if (size != info.Size || !string.Equals(sha, info.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(part);
            throw new InvalidOperationException("The downloaded installer is damaged or incomplete (check failed). Try again later.");
        }

        if (File.Exists(file))
        {
            File.Delete(file);
        }

        File.Move(part, file);
        return file;
    }

    /// <summary>
    /// Starts a small script that waits for this agent to close, installs the MSI (Windows asks for
    /// permission), then starts the agent again in the tray. The caller must exit right after.
    /// </summary>
    public static void InstallAndRestart(string msiPath)
    {
        var exe = Environment.ProcessPath ?? Application.ExecutablePath;
        var log = Path.Combine(Path.GetDirectoryName(msiPath)!, "install.log");
        var script = Path.Combine(Path.GetDirectoryName(msiPath)!, "update.cmd");
        File.WriteAllText(script,
            "@echo off\r\n" +
            "ping -n 4 127.0.0.1 >nul\r\n" +
            $"start \"\" /wait msiexec /i \"{msiPath}\" /passive /norestart /l*v \"{log}\"\r\n" +
            $"start \"\" \"{exe}\" --tray\r\n");

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c \"" + script + "\"",
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            UseShellExecute = false,
        });
    }
}
