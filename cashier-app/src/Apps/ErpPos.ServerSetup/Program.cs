using ErpPos.ServerSetup;

// ERPPOS server setup (PLAN §2.3, Phase 0 installer). Run elevated by the app when a PC is made
// the server, and by the uninstaller. Every step can run again safely.
//
//   ErpPos.ServerSetup install-server [--port 5080]   database + services + firewall
//   ErpPos.ServerSetup uninstall-server [--delete-data]
//   ErpPos.ServerSetup status
var command = args.FirstOrDefault()?.ToLowerInvariant() ?? "status";
var log = new SetupLog();
try
{
    var layout = InstallLayout.Detect(args);
    var setup = new ServerInstaller(layout, log);
    switch (command)
    {
        case "install-server":
            await setup.InstallAsync(port: ReadInt(args, "--port") ?? 5080).ConfigureAwait(false);
            log.Write("OK: the server is installed and running.");
            return 0;
        case "uninstall-server":
            setup.Uninstall(deleteData: args.Contains("--delete-data", StringComparer.OrdinalIgnoreCase));
            log.Write("OK: the server services were removed.");
            return 0;
        case "start-services":
            // After an update the installer stopped the services to replace files: start them again (server PCs only).
            setup.StartIfInstalled();
            return 0;
        case "status":
            setup.WriteStatus();
            return 0;
        default:
            log.Write($"Unknown command '{command}'. Use install-server, uninstall-server or status.");
            return 2;
    }
}
catch (SetupException ex)
{
    log.Write("FAILED: " + ex.Message);
    return ex.ExitCode;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or MySqlConnector.MySqlException or HttpRequestException)
{
    log.Write("FAILED: " + ex);
    return 1;
}

static int? ReadInt(string[] args, string name)
{
    var i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
    return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var value) ? value : null;
}
