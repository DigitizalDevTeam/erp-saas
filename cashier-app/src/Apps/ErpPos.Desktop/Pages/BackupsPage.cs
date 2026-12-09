using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Platform.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Backups (AUDIT D18): status, daily schedule, back up now, download (USB stick), and restore.
/// Restore replaces all data, so it is only offered on the server PC and needs the admin's PIN.
/// </summary>
public sealed partial class BackupsViewModel(IdentityApi api, ShellViewModel shell) : ObservableObject, IPageActivated
{
    public ObservableCollection<BackupRow> Backups { get; } = [];

    [ObservableProperty]
    public partial string? Folder { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolMissing))]
    public partial string? ToolPath { get; set; }

    public bool ToolMissing => ToolPath is null && Loaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolMissing))]
    public partial bool Loaded { get; set; }

    [ObservableProperty]
    public partial string? NextDaily { get; set; }

    [ObservableProperty]
    public partial string? LastBackup { get; set; }

    [ObservableProperty]
    public partial bool IsServerPc { get; set; }

    [ObservableProperty]
    public partial bool DailyEnabled { get; set; } = true;

    [ObservableProperty]
    public partial string DailyAt { get; set; } = "02:00";

    [ObservableProperty]
    public partial double Keep { get; set; } = 14;

    /// <summary>A backup or restore is running (buttons disabled, progress shown).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsBusy { get; set; }

    public bool IsIdle => !IsBusy;

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    // ---- restore confirmation -----------------------------------------------------------------

    /// <summary>The backup waiting for confirmation (shows the warning card).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirming))]
    public partial BackupRow? PendingRestore { get; set; }

    public bool IsConfirming => PendingRestore is not null;

    [ObservableProperty]
    public partial string? ConfirmPin { get; set; }

    public void OnActivated() => LoadCommand.Execute(null);

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var status = await api.GetAsync<BackupStatus>(BackupApi.Backups).ConfigureAwait(true);
            if (status is null)
            {
                return;
            }

            var culture = LocalizationManager.Instance.Culture;
            Backups.Clear();
            foreach (var b in status.Backups)
            {
                Backups.Add(new BackupRow(b));
            }

            Folder = status.Folder;
            ToolPath = status.ToolPath;
            IsServerPc = status.IsServerPc;
            IsBusy = status.IsBusy;
            (DailyEnabled, DailyAt, Keep) = (status.Settings.DailyEnabled, status.Settings.DailyAt, status.Settings.Keep);
            NextDaily = status.NextDailyUtc?.ToLocalTime().ToString("g", culture) ?? LocalizationManager.Instance["Backup_Off"];
            LastBackup = (status.Backups.Count > 0 ? status.Backups[0] : null)?.CreatedAtUtc.ToLocalTime().ToString("g", culture) ?? LocalizationManager.Instance["Backup_Never"];
            Loaded = true;
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task BackupNowAsync()
    {
        IsBusy = true;
        Show(LocalizationManager.Instance["Backup_Running"], error: false);
        try
        {
            var result = await api.SendJsonLongAsync<BackupResult>(HttpMethod.Post, BackupApi.Backups, new { }).ConfigureAwait(true);
            Report(result, "Backup_Done");
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
        finally
        {
            IsBusy = false;
        }

        await LoadAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        try
        {
            var result = await api.SendJsonAsync<BackupResult>(HttpMethod.Put, BackupApi.Settings,
                new BackupSettings(DailyEnabled, DailyAt.Trim(), (int)Keep)).ConfigureAwait(true);
            Report(result, "Users_Saved");
            await LoadAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    /// <summary>Copies a backup to a USB stick or another folder.</summary>
    [RelayCommand]
    private async Task DownloadAsync(BackupRow? row)
    {
        if (row is null)
        {
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = row.Name, Filter = "ERP SAAS CASHIER APP backup|*.zip", DefaultExt = ".zip" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var ok = await api.DownloadToFileAsync(BackupApi.File(row.Name), dialog.FileName).ConfigureAwait(true);
            Show(LocalizationManager.Instance[ok ? "Backup_Saved" : "Common_Error"], error: !ok);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>A backup from a USB stick (server PC only): uploaded to the list, then restored from there.</summary>
    [RelayCommand]
    private async Task ImportAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "ERP SAAS CASHIER APP backup|*.zip" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await api.UploadFileAsync<BackupResult>(BackupApi.Upload, dialog.FileName, "application/zip").ConfigureAwait(true);
            Report(result, "Backup_Imported");
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
        finally
        {
            IsBusy = false;
        }

        await LoadAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private void AskRestore(BackupRow? row)
    {
        PendingRestore = row;
        ConfirmPin = null;
        Message = null;
    }

    [RelayCommand]
    private void CancelRestore()
    {
        PendingRestore = null;
        ConfirmPin = null;
    }

    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (PendingRestore is not { } row || string.IsNullOrEmpty(ConfirmPin))
        {
            return;
        }

        IsBusy = true;
        Show(LocalizationManager.Instance["Backup_Restoring"], error: false);
        try
        {
            var result = await api.SendJsonLongAsync<BackupResult>(HttpMethod.Post, BackupApi.Restore(row.Name), new RestoreRequest(ConfirmPin)).ConfigureAwait(true);
            ConfirmPin = null;
            if (result is { Success: true })
            {
                // All data was replaced (users and PINs too): everyone logs in again.
                PendingRestore = null;
                api.Logout();
                shell.Navigate<Login.LoginViewModel>();
                return;
            }

            Report(result, "Backup_Done");
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Report(BackupResult? result, string okKey)
    {
        var t = LocalizationManager.Instance;
        if (result is { Success: true })
        {
            Show(t[okKey], error: false);
            return;
        }

        var text = t["Backup_Err_" + (result?.ErrorCode ?? "failed").Replace('.', '_')];
        Show(text.StartsWith('[') ? result?.ErrorMessage ?? t["Common_Error"] : text + (result?.ErrorCode is "backup.failed" or "backup.restore_failed" ? " " + result.ErrorMessage : string.Empty), error: true);
    }

    private void Show(string text, bool error)
    {
        Message = text;
        MessageIsError = error;
    }
}

/// <summary>A backup in the list.</summary>
public sealed class BackupRow(BackupInfo info)
{
    public string Name { get; } = info.Name;

    public string When { get; } = info.CreatedAtUtc.ToLocalTime().ToString("g", LocalizationManager.Instance.Culture);

    public string KindKey { get; } = "BackupKind_" + info.Kind.Replace('-', '_');

    public string Size { get; } = info.SizeBytes switch
    {
        < 1024 * 1024 => (info.SizeBytes / 1024.0).ToString("0", CultureInfo.CurrentCulture) + " KB",
        _ => (info.SizeBytes / 1024.0 / 1024.0).ToString("0.0", CultureInfo.CurrentCulture) + " MB",
    };

    public string Version { get; } = info.AppVersion;
}

public partial class BackupsView
{
    public BackupsView() => InitializeComponent();
}
