using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using ErpPos.Platform.Contracts;
using ErpPos.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Platform.Hub.Backups;

/// <summary>Set while a restore replaces the database: every request gets "maintenance" (503).</summary>
internal sealed class MaintenanceState
{
    public volatile bool IsOn;
}

/// <summary>
/// Backups of the whole installation: the database (SQL dump) and the server's files (logos,
/// employee documents) in one .zip with a manifest. Daily automatic backups, before every schema
/// update, before every restore, and on demand. A restore always takes a safety backup first and
/// puts it back by itself if anything fails.
/// </summary>
internal sealed partial class BackupService(
    DatabaseTools tools, FileStore files, HubOptions hub, IServiceScopeFactory scopes, MaintenanceState maintenance, ILogger<BackupService> logger) : IDisposable
{
    private const int FormatVersion = 1;
    private const string ManifestEntry = "manifest.json";
    private const string DatabaseEntry = "database.sql";
    private const string FilesPrefix = "files/";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly SemaphoreSlim _busy = new(1, 1);

    public string Folder => Path.Combine(hub.ResolvedDataDirectory, "backups");

    private string SettingsFile => Path.Combine(hub.ResolvedDataDirectory, "backup-settings.json");

    public bool IsBusy => _busy.CurrentCount == 0;

    public void Dispose() => _busy.Dispose();

    // ---- settings (a file next to the data, so a restore never changes them) ------------------

    public BackupSettings GetSettings()
    {
        try
        {
            if (File.Exists(SettingsFile) && JsonSerializer.Deserialize<BackupSettings>(File.ReadAllText(SettingsFile), Json) is { } saved)
            {
                return saved;
            }
        }
        catch (JsonException)
        {
            // fall back to defaults
        }

        return new BackupSettings(DailyEnabled: true, DailyAt: "02:00", Keep: 14);
    }

    public BackupResult SaveSettings(BackupSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!TimeOnly.TryParseExact(settings.DailyAt, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            return BackupResult.Fail("backup.time", "Use a time like 02:00.");
        }

        if (settings.Keep is < 1 or > 365)
        {
            return BackupResult.Fail("backup.keep", "Keep between 1 and 365 backups.");
        }

        Directory.CreateDirectory(hub.ResolvedDataDirectory);
        File.WriteAllText(SettingsFile, JsonSerializer.Serialize(settings, Json));
        return BackupResult.Ok();
    }

    /// <summary>Next automatic backup (UTC), or null when switched off.</summary>
    public DateTime? NextDailyUtc(DateTime nowLocal)
    {
        var s = GetSettings();
        if (!s.DailyEnabled || !TimeOnly.TryParseExact(s.DailyAt, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
        {
            return null;
        }

        // Today's time if it hasn't been done yet (or "now" when the PC was off at that time), else tomorrow.
        var todayAt = nowLocal.Date + at.ToTimeSpan();
        var next = HasDailyFor(DateOnly.FromDateTime(nowLocal)) ? todayAt.AddDays(1)
            : nowLocal <= todayAt ? todayAt
            : nowLocal;
        return next.ToUniversalTime();
    }

    public bool HasDailyFor(DateOnly localDay) =>
        List().Any(b => b.Kind == BackupKinds.Daily && DateOnly.FromDateTime(b.CreatedAtUtc.ToLocalTime()) == localDay);

    // ---- list -------------------------------------------------------------------------------

    public IReadOnlyList<BackupInfo> List()
    {
        if (!Directory.Exists(Folder))
        {
            return [];
        }

        var list = new List<BackupInfo>();
        foreach (var path in Directory.GetFiles(Folder, "*.zip"))
        {
            if (ReadManifest(path) is { } m)
            {
                list.Add(new BackupInfo(Path.GetFileName(path), m.Kind, m.CreatedAtUtc, new FileInfo(path).Length, m.AppVersion, m.SchemaVersion));
            }
        }

        return list.OrderByDescending(b => b.CreatedAtUtc).ToList();
    }

    /// <summary>Full path of a backup by name; null for anything that is not a backup in the folder.</summary>
    public string? PathOf(string name)
    {
        var safe = Path.GetFileName(name);
        if (string.IsNullOrEmpty(safe) || safe != name || !safe.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var path = Path.Combine(Folder, safe);
        return File.Exists(path) ? path : null;
    }

    // ---- create -----------------------------------------------------------------------------

    public async Task<BackupResult> CreateAsync(string kind, CancellationToken ct = default)
    {
        if (!await _busy.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return BackupResult.Fail("backup.busy", "A backup or restore is already running.");
        }

        try
        {
            return await CreateCoreAsync(kind, ct).ConfigureAwait(false);
        }
        finally
        {
            _busy.Release();
        }
    }

    private async Task<BackupResult> CreateCoreAsync(string kind, CancellationToken ct)
    {
        if (tools.DumpTool is null)
        {
            return BackupResult.Fail("backup.no_tool", "The database backup program was not found on the server PC.");
        }

        Directory.CreateDirectory(Folder);
        var created = DateTime.UtcNow;
        var name = $"erppos-{created.ToLocalTime():yyyyMMdd-HHmmss}-{kind}.zip";
        var work = Path.Combine(Path.GetTempPath(), "erppos-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var sql = Path.Combine(work, DatabaseEntry);
            await tools.DumpAsync(sql, ct).ConfigureAwait(false);

            var manifest = new Manifest(FormatVersion, kind, created, AppVersion(), await SchemaVersionAsync(ct).ConfigureAwait(false), tools.DatabaseName);
            var partial = Path.Combine(Folder, name + ".partial");
            using (var zip = ZipFile.Open(partial, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry(ManifestEntry);
                await using (var stream = await entry.OpenAsync(ct).ConfigureAwait(false))
                {
                    await JsonSerializer.SerializeAsync(stream, manifest, Json, ct).ConfigureAwait(false);
                }

                await zip.CreateEntryFromFileAsync(sql, DatabaseEntry, CompressionLevel.Optimal, ct).ConfigureAwait(false);
                if (Directory.Exists(files.Root))
                {
                    foreach (var file in Directory.GetFiles(files.Root))
                    {
                        await zip.CreateEntryFromFileAsync(file, FilesPrefix + Path.GetFileName(file), CompressionLevel.Optimal, ct).ConfigureAwait(false);
                    }
                }
            }

            // Only a complete file gets the .zip name, so a crash never leaves a broken backup in the list.
            File.Move(partial, Path.Combine(Folder, name), overwrite: true);
            LogCreated(logger, name);
            Prune();
            return BackupResult.Ok(name);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            LogFailed(logger, ex, kind);
            return BackupResult.Fail("backup.failed", ex.Message);
        }
        finally
        {
            TryDeleteDirectory(work);
        }
    }

    /// <summary>Keeps the newest N automatic backups; manual and uploaded ones stay until removed by hand.</summary>
    private void Prune()
    {
        var keep = GetSettings().Keep;
        foreach (var old in List().Where(b => b.Kind is not (BackupKinds.Manual or BackupKinds.Uploaded)).Skip(keep))
        {
            try
            {
                File.Delete(Path.Combine(Folder, old.Name));
            }
            catch (IOException)
            {
                // in use (being downloaded); next time
            }
        }
    }

    // ---- upload -----------------------------------------------------------------------------

    /// <summary>Saves an uploaded backup (from another PC or a USB stick) after checking it is one of ours.</summary>
    public async Task<BackupResult> SaveUploadAsync(Stream body, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        Directory.CreateDirectory(Folder);
        var name = $"erppos-{DateTime.Now:yyyyMMdd-HHmmss}-{BackupKinds.Uploaded}.zip";
        var partial = Path.Combine(Folder, name + ".partial");
        await using (var file = File.Create(partial))
        {
            await body.CopyToAsync(file, ct).ConfigureAwait(false);
        }

        if (ReadManifest(partial) is null)
        {
            File.Delete(partial);
            return BackupResult.Fail("backup.invalid", "This file is not an ERPPOS backup.");
        }

        File.Move(partial, Path.Combine(Folder, name));
        return BackupResult.Ok(name);
    }

    // ---- restore ----------------------------------------------------------------------------

    public async Task<BackupResult> RestoreAsync(string name, CancellationToken ct = default)
    {
        if (PathOf(name) is not { } path || ReadManifest(path) is not { } manifest)
        {
            return BackupResult.Fail("backup.not_found", "Backup not found.");
        }

        // A backup from a newer version has tables this version does not know.
        using (var scope = scopes.CreateScope())
        {
            var known = scope.ServiceProvider.GetRequiredService<ErpPosDbContext>().Database.GetMigrations().ToList();
            if (manifest.SchemaVersion.Length > 0 && !known.Contains(manifest.SchemaVersion))
            {
                return BackupResult.Fail("backup.newer", "This backup comes from a newer version of ERPPOS. Update this server first.");
            }
        }

        if (!await _busy.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return BackupResult.Fail("backup.busy", "A backup or restore is already running.");
        }

        try
        {
            var safety = await CreateCoreAsync(BackupKinds.BeforeRestore, ct).ConfigureAwait(false);
            if (!safety.Success)
            {
                return BackupResult.Fail("backup.safety_failed", "The safety backup failed, so nothing was changed: " + safety.ErrorMessage);
            }

            maintenance.IsOn = true;
            try
            {
                await ApplyAsync(path, ct).ConfigureAwait(false);
                LogRestored(logger, name);
                return BackupResult.Ok(name);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or DbUpdateException or MySqlConnector.MySqlException)
            {
                LogRestoreFailed(logger, ex, name);
                try
                {
                    await ApplyAsync(PathOf(safety.Name!)!, CancellationToken.None).ConfigureAwait(false);
                    return BackupResult.Fail("backup.restore_failed", "The restore failed and the previous data was put back: " + ex.Message);
                }
                catch (Exception rollback) when (rollback is InvalidOperationException or IOException or InvalidDataException or DbUpdateException or MySqlConnector.MySqlException)
                {
                    LogRollbackFailed(logger, rollback, safety.Name!);
                    return BackupResult.Fail("backup.rollback_failed", $"The restore failed and putting back {safety.Name} also failed. Restore that backup by hand.");
                }
            }
            finally
            {
                maintenance.IsOn = false;
            }
        }
        finally
        {
            _busy.Release();
        }
    }

    /// <summary>Database + files from a backup, then the schema is brought up to this version.</summary>
    private async Task ApplyAsync(string path, CancellationToken ct)
    {
        var work = Path.Combine(Path.GetTempPath(), "erppos-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            using (var zip = ZipFile.OpenRead(path))
            {
                var sql = zip.GetEntry(DatabaseEntry) ?? throw new InvalidDataException("The backup has no database.");
                await sql.ExtractToFileAsync(Path.Combine(work, DatabaseEntry), overwrite: true, ct).ConfigureAwait(false);
                Directory.CreateDirectory(Path.Combine(work, "files"));
                foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith(FilesPrefix, StringComparison.Ordinal) && e.Name.Length > 0))
                {
                    // Only plain names: a crafted entry can't write outside the folder.
                    var target = Path.Combine(work, "files", Path.GetFileName(entry.Name));
                    await entry.ExtractToFileAsync(target, overwrite: true, ct).ConfigureAwait(false);
                }
            }

            await tools.ImportAsync(Path.Combine(work, DatabaseEntry), ct).ConfigureAwait(false);

            // Files: the restored set replaces the current one.
            Directory.CreateDirectory(files.Root);
            foreach (var current in Directory.GetFiles(files.Root))
            {
                File.Delete(current);
            }

            foreach (var restored in Directory.GetFiles(Path.Combine(work, "files")))
            {
                File.Copy(restored, Path.Combine(files.Root, Path.GetFileName(restored)), overwrite: true);
            }

            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ErpPosDbContext>().Database.MigrateAsync(ct).ConfigureAwait(false);

            // An older backup lacks permissions and settings added since; device keys must be checked again.
            await scope.ServiceProvider.GetRequiredService<ErpPos.Identity.Application.PermissionService>().EnsureDefaultsAsync(ct).ConfigureAwait(false);
            await scope.ServiceProvider.GetRequiredService<ErpPos.Settings.Infrastructure.SettingsService>().EnsureDefaultsAsync(ct).ConfigureAwait(false);
            await scope.ServiceProvider.GetRequiredService<ErpPos.Inventory.Infrastructure.InventorySetupService>().EnsureDefaultsAsync(ct).ConfigureAwait(false);
            scope.ServiceProvider.GetRequiredService<ErpPos.Identity.Application.DeviceKeyCache>().Clear();
        }
        finally
        {
            TryDeleteDirectory(work);
        }
    }

    // ---- helpers ----------------------------------------------------------------------------

    private async Task<string> SchemaVersionAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var applied = await scope.ServiceProvider.GetRequiredService<ErpPosDbContext>().Database.GetAppliedMigrationsAsync(ct).ConfigureAwait(false);
        return applied.LastOrDefault() ?? string.Empty;
    }

    private static string AppVersion() =>
        typeof(BackupService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";

    private static Manifest? ReadManifest(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            if (zip.GetEntry(ManifestEntry) is not { } entry || zip.GetEntry(DatabaseEntry) is null)
            {
                return null;
            }

            using var stream = entry.Open();
            var m = JsonSerializer.Deserialize<Manifest>(stream, Json);
            return m is { Format: FormatVersion } ? m : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (IOException)
        {
            // temp folder; Windows cleans it
        }
    }

    private sealed record Manifest(int Format, string Kind, DateTime CreatedAtUtc, string AppVersion, string SchemaVersion, string Database);

    [LoggerMessage(Level = LogLevel.Information, Message = "Backup created: {Name}")]
    private static partial void LogCreated(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Error, Message = "Backup ({Kind}) failed")]
    private static partial void LogFailed(ILogger logger, Exception ex, string kind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Database restored from {Name}")]
    private static partial void LogRestored(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Error, Message = "Restore of {Name} failed; putting the safety backup back")]
    private static partial void LogRestoreFailed(ILogger logger, Exception ex, string name);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Putting back the safety backup {Name} failed")]
    private static partial void LogRollbackFailed(ILogger logger, Exception ex, string name);
}
