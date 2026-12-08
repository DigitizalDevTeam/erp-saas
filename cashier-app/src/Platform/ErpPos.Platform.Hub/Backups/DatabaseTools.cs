using System.Diagnostics;
using MySqlConnector;

namespace ErpPos.Platform.Hub.Backups;

/// <summary>
/// Runs the database's own dump and client programs (mariadb-dump / mariadb, or mysqldump / mysql
/// on development PCs). They produce a plain SQL file that any MariaDB of the same or a newer
/// version can read, which is the most dependable backup format.
/// </summary>
internal sealed class DatabaseTools(IConfiguration configuration)
{
    private readonly MySqlConnectionStringBuilder _connection = new(configuration.GetConnectionString("Main") ?? string.Empty);

    public string DatabaseName => _connection.Database;

    /// <summary>The dump program, or null when none is installed.</summary>
    public string? DumpTool => Find("mariadb-dump.exe", "mysqldump.exe");

    public string? ClientTool => DumpTool is { } dump
        ? First(Path.GetDirectoryName(dump)!, "mariadb.exe", "mysql.exe")
        : Find("mariadb.exe", "mysql.exe");

    /// <summary>Writes the whole database as SQL (consistent snapshot, no locks for InnoDB).</summary>
    public async Task DumpAsync(string outputFile, CancellationToken ct)
    {
        var tool = DumpTool ?? throw new InvalidOperationException("No database dump program (mariadb-dump / mysqldump) was found.");
        await RunAsync(tool,
        [
            ..ConnectionArguments(),
            "--single-transaction", "--routines", "--triggers", "--hex-blob", "--no-tablespaces",
            "--default-character-set=utf8mb4", "--skip-comments", $"--result-file={outputFile}", DatabaseName,
        ], stdinFile: null, ct).ConfigureAwait(false);
    }

    /// <summary>Replaces the database with the SQL file (drop, create, import).</summary>
    public async Task ImportAsync(string sqlFile, CancellationToken ct)
    {
        var tool = ClientTool ?? throw new InvalidOperationException("No database client program (mariadb / mysql) was found.");
        var builder = new MySqlConnectionStringBuilder(_connection.ConnectionString) { Database = string.Empty };
        await using (var connection = new MySqlConnection(builder.ConnectionString))
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            var name = DatabaseName.Replace("`", "``", StringComparison.Ordinal);
            await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // the name comes from our own configuration and is quoted
            command.CommandText = $"DROP DATABASE IF EXISTS `{name}`; CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;";
#pragma warning restore CA2100
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        MySqlConnection.ClearAllPools();
        await RunAsync(tool, [..ConnectionArguments(), "--default-character-set=utf8mb4", DatabaseName], sqlFile, ct).ConfigureAwait(false);
    }

    private string[] ConnectionArguments() =>
        [$"--host={_connection.Server}", $"--port={_connection.Port}", $"--user={_connection.UserID}"];

    private async Task RunAsync(string tool, string[] arguments, string? stdinFile, CancellationToken ct)
    {
        var start = new ProcessStartInfo(tool)
        {
            RedirectStandardError = true,
            RedirectStandardInput = stdinFile is not null,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in arguments)
        {
            start.ArgumentList.Add(a);
        }

        // The password goes through the environment, never the command line (visible to other users).
        start.Environment["MYSQL_PWD"] = _connection.Password;

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {tool}.");
        var errors = process.StandardError.ReadToEndAsync(ct);
        var output = process.StandardOutput.ReadToEndAsync(ct);
        if (stdinFile is not null)
        {
            await using (var input = File.OpenRead(stdinFile))
            {
                await input.CopyToAsync(process.StandardInput.BaseStream, ct).ConfigureAwait(false);
            }

            process.StandardInput.Close();
        }

        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        var errorText = await errors.ConfigureAwait(false);
        await output.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{Path.GetFileName(tool)} failed ({process.ExitCode}): {errorText.Trim()}");
        }
    }

    private string? Find(params string[] names)
    {
        foreach (var dir in SearchDirectories())
        {
            if (First(dir, names) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static string? First(string dir, params string[] names) =>
        names.Select(n => Path.Combine(dir, n)).FirstOrDefault(File.Exists);

    /// <summary>Configured folder first, then the bundled / installed MariaDB, Laragon (development), PATH.</summary>
    private IEnumerable<string> SearchDirectories()
    {
        if (configuration["Backup:BinDirectory"] is { Length: > 0 } configured)
        {
            yield return configured;
        }

        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"C:\laragon\bin\mariadb", @"C:\laragon\bin\mysql" })
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            var candidates = root.EndsWith("Program Files", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(root).StartsWith("Program", StringComparison.OrdinalIgnoreCase)
                ? Directory.GetDirectories(root, "MariaDB*")
                : Directory.GetDirectories(root);
            foreach (var dir in candidates.OrderDescending(StringComparer.OrdinalIgnoreCase))
            {
                yield return Path.Combine(dir, "bin");
            }
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            yield return dir;
        }
    }
}
