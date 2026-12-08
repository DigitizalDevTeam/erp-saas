using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Identity.Contracts;

namespace ErpPos.Desktop.Approvals;

/// <summary>
/// The one manager-approval dialog for every sensitive action (LOGIN-POS-SECURITY §3.4).
/// If the user already has the "direct" level, no dialog is shown. Returns the approval id to send
/// with the action, or null when cancelled / not allowed.
/// </summary>
public sealed class ApprovalPrompt(IdentityApi api)
{
    /// <summary>Approval id when approved, <see cref="Guid.Empty"/> when not needed (user may act directly), null when refused.</summary>
    public async Task<Guid?> RequestAsync(string actionCode, string actionDescription, bool requireReason, Guid? targetId = null, string? targetType = null)
    {
        var level = api.PermissionLevel(actionCode);
        if (level == PermissionMode.Direct)
        {
            return Guid.Empty;
        }

        if (level == PermissionMode.None)
        {
            MessageBox.Show(LocalizationManager.Instance["Approval_NotAllowed"], "ERP SAAS CASHIER APP", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        var vm = new ApprovalViewModel(api, actionCode, actionDescription, requireReason, targetId, targetType);
        await vm.LoadApproversAsync().ConfigureAwait(true);
        var window = new ApprovalWindow { DataContext = vm, Owner = Application.Current.MainWindow };
        vm.Close = approved => window.DialogResult = approved;
        return window.ShowDialog() == true ? vm.ApprovalId : null;
    }
}

public sealed partial class ApprovalViewModel(
    IdentityApi api, string actionCode, string actionDescription, bool requireReason, Guid? targetId, string? targetType)
    : ObservableObject
{
    public string ActionDescription { get; } = actionDescription;

    public bool RequireReason { get; } = requireReason;

    public ObservableCollection<ApproverTile> Approvers { get; } = [];

    public Action<bool>? Close { get; set; }

    public Guid? ApprovalId { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand))]
    public partial ApproverTile? SelectedApprover { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand))]
    public partial string Reason { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinDots))]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand))]
    public partial string Pin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Error { get; set; }

    public string PinDots => new('●', Pin.Length);

    public async Task LoadApproversAsync()
    {
        foreach (var a in await api.ListApproversAsync(actionCode).ConfigureAwait(true))
        {
            Approvers.Add(a);
        }

        SelectedApprover = Approvers.Count == 1 ? Approvers[0] : null;
    }

    [RelayCommand]
    private void Digit(string digit)
    {
        if (Pin.Length < 6)
        {
            Pin += digit;
        }
    }

    [RelayCommand]
    private void Backspace()
    {
        if (Pin.Length > 0)
        {
            Pin = Pin[..^1];
        }
    }

    private bool CanApprove() =>
        SelectedApprover is not null && Pin.Length >= 4 && (!RequireReason || !string.IsNullOrWhiteSpace(Reason));

    [RelayCommand(CanExecute = nameof(CanApprove))]
    private async Task ApproveAsync()
    {
        var t = LocalizationManager.Instance;
        try
        {
            var result = await api.ApproveAsync(new ApprovalRequest(
                actionCode, targetType, targetId, Reason, SelectedApprover!.UserId, Pin)).ConfigureAwait(true);
            if (result.Success)
            {
                ApprovalId = result.ApprovalId;
                Close?.Invoke(true);
                return;
            }

            Error = result.ErrorCode switch
            {
                "pin.wrong" => t["Login_WrongPin"],
                "user.locked" => t["Login_Locked"],
                _ => t["Approval_NotAllowed"],
            };
            Pin = string.Empty;
        }
        catch (HttpRequestException)
        {
            Error = t["Server_Unreachable"];
        }
    }

    [RelayCommand]
    private void Cancel() => Close?.Invoke(false);
}
