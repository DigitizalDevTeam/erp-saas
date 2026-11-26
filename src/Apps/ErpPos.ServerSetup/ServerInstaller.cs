using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using MySqlConnector;

namespace ErpPos.ServerSetup;

/// <summary>A setup step failed with a message the app can show.</summary>
public sealed class SetupException(string message, int exitCode = 1) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}

/// <summary>Where the installed parts are (the MSI puts them side by side under Program Files\ERPPOS).</summary>
public sealed record InstallLayout(string Root, string HubExe, string MariaDbBin)
{
    public static InstallLayout Detect(string[] args)
    {
        var i = Array.FindIndex(args, a => string.Equals(a, "--root", StringComparison.OrdinalIgnoreCase));
        var root = i >= 0 && i + 1 < args.Length
            ? args[i + 1]
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        return new InstallLayout(root, Path.Combine(root, "hub", "ErpPos.Platform.Hub.exe"), Path.Combine(root, "mariadb", "bin"));
    }
}

/// <summary>Writes to the console and to %ProgramData%\ErpPos\logs\server-setup.log.</summary>
public sealed class SetupLog
{
    private readonly string _file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ErpPos", "logs", "server-setup.log");

    public void Write(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}";
        Console.WriteLine(line);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.AppendAllText(_file, line + Environment.NewLine);
        }
        catch (IOException)
        {
            // logging must never stop the setup
        }
    }
}

/// <summary>
/// Makes this PC the ERPPOS server: MariaDB on 127.0.0.1 only (its own port, so it never clashes
/// with another MySQL), a database user with a random password, the Hub as a Windows service that
/// restarts on failure, and firewall rules for the API and LAN discovery.
/// </summary>
public sealed class ServerInstaller(InstallLayout layout, SetupLog log)
{
    public const string DatabaseService = "ErpPosMariaDB";
    public const string HubService = "ErpPosHub";
    public const int DatabasePort = 3307;
    public const int DiscoveryPort = 47800;
    private const string DatabaseName = "erppos";
    private const string DatabaseUser = "erppos";
    private const string FirewallApi = "ERPPOS Server (TCP)";
    private const string FirewallDiscovery = "ERPPOS Discovery (UDP)";

    private static readonly string DataRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ErpPos");
    private static readonly string DatabaseData = Path.Combine(DataRoot, "mariadb-data");
    private static readonly string HubData = Path.Combine(DataRoot, "hub");
    private static readonly string RootSecretFile = Path.Combine(HubData, "db-root.secret");
    private static readonly string HubSettingsFile = Path.Combine(HubData, "hub.json");
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    // ---- install ----------------------------------------------------------------------------

    public async Task InstallAsync(int port)
    {
        RequireAdministrator();
        RequireFile(layout.HubExe, "The server program");
        RequireFile(Path.Combine(layout.MariaDbBin, "mariadb-install-db.exe"), "The bundled MariaDB");
        Directory.CreateDirectory(HubData);
        Protect(DataRoot, isFolder: true);

        var rootPassword = await EnsureDatabaseServiceAsync().ConfigureAwait(false);
        var appPassword = await EnsureDatabaseAndUserAsync(rootPassword).ConfigureAwait(false);
        WriteHubSettings(appPassword, port);
        EnsureHubService();
        EnsureFirewall(port);
        await WaitForHubAsync(port).ConfigureAwait(false);
    }

    /// <summary>Creates the MariaDB data folder and service once; afterwards only makes sure it runs.</summary>
    private async Task<string> EnsureDatabaseServiceAsync()
    {
        string rootPassword;
        if (!ServiceExists(DatabaseService))
        {
            if (Directory.Exists(DatabaseData) && Directory.EnumerateFileSystemEntries(DatabaseData).Any())
            {
                // Reinstall over existing data: register the service again, keep the data and its password.
                rootPassword = ReadSecret(RootSecretFile) ?? throw new SetupException(
                    $"The database folder {DatabaseData} already has data, but its password file is missing. Move the folder away or restore the password file.");
                Run("sc.exe", "create", DatabaseService, "binPath=", $"\"{Path.Combine(layout.MariaDbBin, "mariadbd.exe")}\" --defaults-file=\"{Path.Combine(DatabaseData, "my.ini")}\" {DatabaseService}",
                    "start=", "auto", "DisplayName=", "ERPPOS Database (MariaDB)");
            }
            else
            {
                rootPassword = NewPassword();
                log.Write("Creating the database (MariaDB) …");
                Run(Path.Combine(layout.MariaDbBin, "mariadb-install-db.exe"),
                    $"--datadir={DatabaseData}", $"--service={DatabaseService}", $"--port={DatabasePort}", $"--password={rootPassword}");
                WriteSecret(RootSecretFile, rootPassword);
            }

            Run("sc.exe", "description", DatabaseService, "Database of the ERPPOS server. Listens only on this PC (127.0.0.1).");
            Run("sc.exe", "failure", DatabaseService, "reset=", "86400", "actions=", "restart/5000/restart/10000/restart/60000");
        }
        else
        {
            rootPassword = ReadSecret(RootSecretFile) ?? throw new SetupException("The database service exists, but its password file is missing.");
        }

        EnsureMyIni();
        StartService(DatabaseService);
        await WaitForPortAsync(DatabasePort, TimeSpan.FromSeconds(60), "the database").ConfigureAwait(false);
        return rootPassword;
    }

    /// <summary>The database only listens on this PC, and always uses full Unicode.</summary>
    private static void EnsureMyIni()
    {
        var ini = Path.Combine(DatabaseData, "my.ini");
        var text = File.Exists(ini) ? File.ReadAllText(ini) : "[mysqld]\n";
        var changed = false;
        foreach (var (key, value) in new[] { ("bind-address", "127.0.0.1"), ("port", DatabasePort.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("character-set-server", "utf8mb4"), ("collation-server", "utf8mb4_unicode_ci") })
        {
            if (!text.Contains(key + "=", StringComparison.OrdinalIgnoreCase))
            {
                text = text.Replace("[mysqld]", $"[mysqld]\n{key}={value}", StringComparison.OrdinalIgnoreCase);
                changed = true;
            }
        }

        if (changed)
        {
            File.WriteAllText(ini, text);
            if (ServiceRunning(DatabaseService))
            {
                Run("sc.exe", "stop", DatabaseService);
                WaitForServiceState(DatabaseService, "STOPPED", TimeSpan.FromSeconds(30));
            }
        }
    }

    private async Task<string> EnsureDatabaseAndUserAsync(string rootPassword)
    {
        var appPassword = ReadAppPasswordFromSettings() ?? NewPassword();
        var builder = new MySqlConnectionStringBuilder
        {
            Server = "127.0.0.1",
            Port = DatabasePort,
            UserID = "root",
            Password = rootPassword,
        };
        await using var connection = new MySqlConnection(builder.ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        foreach (var sql in new[]
                 {
                     $"CREATE DATABASE IF NOT EXISTS `{DatabaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci",
                     $"CREATE USER IF NOT EXISTS '{DatabaseUser}'@'localhost' IDENTIFIED BY @pw",
                     $"CREATE USER IF NOT EXISTS '{DatabaseUser}'@'127.0.0.1' IDENTIFIED BY @pw",
                     $"ALTER USER '{DatabaseUser}'@'localhost' IDENTIFIED BY @pw",
                     $"ALTER USER '{DatabaseUser}'@'127.0.0.1' IDENTIFIED BY @pw",
                     $"GRANT ALL PRIVILEGES ON `{DatabaseName}`.* TO '{DatabaseUser}'@'localhost'",
                     $"GRANT ALL PRIVILEGES ON `{DatabaseName}`.* TO '{DatabaseUser}'@'127.0.0.1'",
                     "FLUSH PRIVILEGES",
                 })
        {
            await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // names are our constants; the password is a parameter
            command.CommandText = sql;
#pragma warning restore CA2100
            command.Parameters.AddWithValue("@pw", appPassword);
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        log.Write("Database and user are ready.");
        return appPassword;
    }

    /// <summary>The Hub reads %ProgramData%\ErpPos\hub\hub.json (only SYSTEM and administrators can read it).</summary>
    private void WriteHubSettings(string appPassword, int port)
    {
        var connection = new MySqlConnectionStringBuilder
        {
            Server = "127.0.0.1",
            Port = DatabasePort,
            Database = DatabaseName,
            UserID = DatabaseUser,
            Password = appPassword,
        }.ConnectionString;
        var settings = new
        {
            ConnectionStrings = new { Main = connection },
            Hub = new { Port = port, DataDirectory = HubData },
            Backup = new { BinDirectory = layout.MariaDbBin },
        };
        File.WriteAllText(HubSettingsFile, JsonSerializer.Serialize(settings, Indented));
        Protect(HubSettingsFile, isFolder: false);
    }

    private void EnsureHubService()
    {
        var binPath = $"\"{layout.HubExe}\"";
        if (ServiceExists(HubService))
        {
            // After an update the program may be in a new place: point the service at it.
            Run("sc.exe", "config", HubService, "binPath=", binPath, "depend=", DatabaseService);
        }
        else
        {
            Run("sc.exe", "create", HubService, "binPath=", binPath, "start=", "delayed-auto", "depend=", DatabaseService, "DisplayName=", "ERPPOS Server");
        }

        Run("sc.exe", "description", HubService, "ERPPOS server: the API the PCs on the network connect to.");
        Run("sc.exe", "failure", HubService, "reset=", "86400", "actions=", "restart/5000/restart/10000/restart/60000");
        if (ServiceRunning(HubService))
        {
            Run("sc.exe", "stop", HubService);
            WaitForServiceState(HubService, "STOPPED", TimeSpan.FromSeconds(30));
        }

        StartService(HubService);
    }

    /// <summary>The API (TCP) and discovery (UDP) on private and domain networks; never on public networks.</summary>
    private static void EnsureFirewall(int port)
    {
        RemoveFirewall();
        Run("netsh.exe", "advfirewall", "firewall", "add", "rule", $"name={FirewallApi}", "dir=in", "action=allow", "protocol=TCP",
            $"localport={port}", "profile=private,domain");
        Run("netsh.exe", "advfirewall", "firewall", "add", "rule", $"name={FirewallDiscovery}", "dir=in", "action=allow", "protocol=UDP",
            $"localport={DiscoveryPort}", "profile=private,domain");
    }

    private async Task WaitForHubAsync(int port)
    {
        log.Write("Waiting for the server to start …");
        using var handler = new SocketsHttpHandler
        {
            // The Hub's own certificate (made on its first start in the data folder): accept exactly that one.
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, certificate, _, _) => IsOwnCertificate(certificate) },
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        var until = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < until)
        {
            try
            {
                using var response = await http.GetAsync(new Uri($"https://127.0.0.1:{port}/api/v1/health")).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // still starting
            }

            await Task.Delay(1000).ConfigureAwait(false);
        }

        throw new SetupException($"The server did not start. See the log in {Path.Combine(DataRoot, "logs")} and the Windows event log.");
    }

    private static bool IsOwnCertificate(System.Security.Cryptography.X509Certificates.X509Certificate? presented)
    {
        var file = Path.Combine(HubData, "server-certificate.pfx");
        if (presented is null || !File.Exists(file))
        {
            return false;
        }

        using var own = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(file, password: null);
        using var seen = new System.Security.Cryptography.X509Certificates.X509Certificate2(presented);
        return own.PublicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(seen.PublicKey.ExportSubjectPublicKeyInfo());
    }

    // ---- uninstall & status -----------------------------------------------------------------

    /// <summary>Removes services and firewall rules. Data stays unless asked (backups live in it).</summary>
    public void Uninstall(bool deleteData)
    {
        RequireAdministrator();
        foreach (var service in new[] { HubService, DatabaseService })
        {
            if (ServiceExists(service))
            {
                if (ServiceRunning(service))
                {
                    Run("sc.exe", "stop", service);
                    WaitForServiceState(service, "STOPPED", TimeSpan.FromSeconds(30));
                }

                Run("sc.exe", "delete", service);
            }
        }

        RemoveFirewall();
        if (deleteData && Directory.Exists(DataRoot))
        {
            Directory.Delete(DataRoot, recursive: true);
            log.Write($"Deleted {DataRoot}.");
        }
    }

    /// <summary>Starts the services when this PC is a server; does nothing on other PCs.</summary>
    public void StartIfInstalled()
    {
        foreach (var service in new[] { DatabaseService, HubService })
        {
            if (ServiceExists(service))
            {
                StartService(service);
                log.Write($"{service} started.");
            }
        }
    }

    public void WriteStatus()
    {
        foreach (var service in new[] { DatabaseService, HubService })
        {
            log.Write($"{service}: {(ServiceExists(service) ? (ServiceRunning(service) ? "running" : "stopped") : "not installed")}");
        }

        log.Write($"Server program: {layout.HubExe} ({(File.Exists(layout.HubExe) ? "found" : "missing")})");
        log.Write($"MariaDB: {layout.MariaDbBin} ({(Directory.Exists(layout.MariaDbBin) ? "found" : "missing")})");
        log.Write($"Data: {DataRoot}");
    }

    // ---- helpers ----------------------------------------------------------------------------

    private static void RemoveFirewall()
    {
        foreach (var rule in new[] { FirewallApi, FirewallDiscovery })
        {
            Run("netsh.exe", ["advfirewall", "firewall", "delete", "rule", $"name={rule}"], allowFailure: true);
        }
    }

    private static void RequireAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new SetupException("Run as administrator.", exitCode: 5);
        }
    }

    private static void RequireFile(string path, string what)
    {
        if (!File.Exists(path))
        {
            throw new SetupException($"{what} was not found at {path}. Repair the ERPPOS installation.");
        }
    }

    private static string NewPassword() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', 'x').Replace('/', 'y').TrimEnd('=');

    private static string? ReadSecret(string path) => File.Exists(path) ? File.ReadAllText(path).Trim() : null;

    private static void WriteSecret(string path, string value)
    {
        File.WriteAllText(path, value);
        Protect(path, isFolder: false);
    }

    private static string? ReadAppPasswordFromSettings()
    {
        try
        {
            if (!File.Exists(HubSettingsFile))
            {
                return null;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(HubSettingsFile));
            var main = doc.RootElement.GetProperty("ConnectionStrings").GetProperty("Main").GetString();
            return main is null ? null : new MySqlConnectionStringBuilder(main).Password is { Length: > 0 } pw ? pw : null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Only SYSTEM (the services) and administrators may read secrets and the data folder.</summary>
    private static void Protect(string path, bool isFolder)
    {
        var grant = isFolder ? "(OI)(CI)F" : "F";
        Run("icacls.exe", path, "/inheritance:r", "/grant:r", $"*S-1-5-18:{grant}", "/grant:r", $"*S-1-5-32-544:{grant}");
    }

    private static bool ServiceExists(string name) => RunQuiet("sc.exe", "query", name).ExitCode == 0;

    private static bool ServiceRunning(string name) => RunQuiet("sc.exe", "query", name).Output.Contains("RUNNING", StringComparison.Ordinal);

    private static void StartService(string name)
    {
        if (!ServiceRunning(name))
        {
            Run("sc.exe", ["start", name], allowFailure: true);
        }

        WaitForServiceState(name, "RUNNING", TimeSpan.FromSeconds(60));
    }

    private static void WaitForServiceState(string name, string state, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            if (RunQuiet("sc.exe", "query", name).Output.Contains(state, StringComparison.Ordinal))
            {
                return;
            }

            Thread.Sleep(500);
        }

        throw new SetupException($"The service {name} did not reach {state}.");
    }

    private static async Task WaitForPortAsync(int port, TimeSpan timeout, string what)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync("127.0.0.1", port).ConfigureAwait(false);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(500).ConfigureAwait(false);
            }
        }

        throw new SetupException($"{what} did not start on port {port}.");
    }

    private static void Run(string file, params string[] arguments) => Run(file, arguments, allowFailure: false);

    private static void Run(string file, string[] arguments, bool allowFailure)
    {
        var (code, output) = RunQuiet(file, arguments);
        if (code != 0 && !allowFailure)
        {
            // Never log passwords passed as arguments.
            var shown = string.Join(' ', arguments.Select(a => a.StartsWith("--password=", StringComparison.Ordinal) ? "--password=***" : a));
            throw new SetupException($"{Path.GetFileName(file)} {shown} failed ({code}): {output.Trim()}");
        }
    }

    private static (int ExitCode, string Output) RunQuiet(string file, params string[] arguments)
    {
        var start = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in arguments)
        {
            start.ArgumentList.Add(a);
        }

        using var process = Process.Start(start) ?? throw new SetupException($"Could not start {file}.");
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
