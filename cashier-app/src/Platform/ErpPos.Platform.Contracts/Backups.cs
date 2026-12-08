namespace ErpPos.Platform.Contracts;

/// <summary>Backup &amp; restore (AUDIT D18). Everything needs "backup.manage"; restore and upload only on the server PC.</summary>
public static class BackupApi
{
    /// <summary>GET status + list; POST = back up now.</summary>
    public const string Backups = "/api/v1/backups";

    public const string Settings = "/api/v1/backups/settings";

    /// <summary>POST a backup .zip as the raw request body (server PC only), e.g. from a USB stick.</summary>
    public const string Upload = "/api/v1/backups/upload";

    public static string File(string name) => $"{Backups}/{Uri.EscapeDataString(name)}/file";

    public static string Restore(string name) => $"{Backups}/{Uri.EscapeDataString(name)}/restore";
}

public static class BackupKinds
{
    public const string Manual = "manual";
    public const string Daily = "daily";
    public const string BeforeUpdate = "before-update";
    public const string BeforeRestore = "before-restore";
    public const string Uploaded = "uploaded";
}

/// <param name="Name">File name, e.g. erppos-20261126-020000-daily.zip.</param>
/// <param name="SchemaVersion">Last database migration in the backup.</param>
public sealed record BackupInfo(string Name, string Kind, DateTime CreatedAtUtc, long SizeBytes, string AppVersion, string SchemaVersion);

/// <param name="DailyAt">Local time "HH:mm" of the automatic backup.</param>
/// <param name="Keep">How many automatic backups are kept (manual ones are never removed automatically).</param>
public sealed record BackupSettings(bool DailyEnabled, string DailyAt, int Keep);

/// <param name="IsServerPc">The caller runs on the server PC (restore and upload are allowed only there).</param>
/// <param name="ToolPath">The database dump program found, or null (backups can't run).</param>
public sealed record BackupStatus(
    IReadOnlyList<BackupInfo> Backups, BackupSettings Settings, string Folder, string? ToolPath, DateTime? NextDailyUtc, bool IsServerPc, bool IsBusy);

/// <summary>Restore is confirmed with the admin's own PIN.</summary>
public sealed record RestoreRequest(string Pin);

public sealed record BackupResult(bool Success, string? ErrorCode, string? ErrorMessage, string? Name = null)
{
    public static BackupResult Ok(string? name = null) => new(true, null, null, name);

    public static BackupResult Fail(string code, string message) => new(false, code, message);
}
