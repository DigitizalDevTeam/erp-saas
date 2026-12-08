using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using ErpPos.Desktop.Localization;
using ErpPos.Platform.Contracts;

namespace ErpPos.Desktop.FirstRun;

/// <summary>
/// Runs the installed server setup helper (setup\ErpPos.ServerSetup.exe next to the app folder)
/// when this PC becomes the server. The helper asks Windows for administrator rights itself.
/// </summary>
internal static class ServerSetupRunner
{
    private static string HelperPath =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "setup", "ErpPos.ServerSetup.exe"));

    private static string LogFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ErpPos", "logs", "server-setup.log");

    /// <summary>Only installed copies have the helper; development runs the Hub by hand.</summary>
    public static bool IsAvailable => File.Exists(HelperPath);

    /// <summary>Is a server already answering on this PC? (any certificate: this is only "is it running")</summary>
    public static async Task<bool> IsServerUpAsync()
    {
        using var handler = new Platform.Client.PinnedServer(() => null).CreateHandler();
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        try
        {
            using var response = await http.GetAsync(new Uri($"https://127.0.0.1:{Discovery.DefaultHubPort}{ApiRoutes.Health}")).ConfigureAwait(true);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    /// <summary>Returns (true, null) when the server runs, else (false, reason to show).</summary>
    public static async Task<(bool Ok, string? Message)> InstallServerAsync()
    {
        var t = LocalizationManager.Instance;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(HelperPath, "install-server")
            {
                UseShellExecute = true, // lets Windows show the administrator prompt (UAC)
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (process is null)
            {
                return (false, t["FirstRun_SetupFailed"]);
            }

            await process.WaitForExitAsync().ConfigureAwait(true);
            return process.ExitCode == 0
                ? (true, null)
                : (false, string.Format(t.Culture, t["FirstRun_SetupFailedLog"], LastLogLine() ?? process.ExitCode.ToString(t.Culture), LogFile));
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // The user said "No" to the administrator prompt.
            return (false, t["FirstRun_SetupCancelled"]);
        }
    }

    private static string? LastLogLine()
    {
        try
        {
            return File.Exists(LogFile) ? File.ReadLines(LogFile).LastOrDefault(l => l.Contains("FAILED", StringComparison.Ordinal)) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}
