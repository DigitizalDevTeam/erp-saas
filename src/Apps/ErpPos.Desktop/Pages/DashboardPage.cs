using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Approvals;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;

namespace ErpPos.Desktop.Pages;

/// <summary>Home page. Role-based widgets (sales, cash, stock alerts, approvals) arrive with their modules (Phase 8).</summary>
public sealed partial class DashboardViewModel(IdentityApi api, ApprovalPrompt approvals) : ObservableObject
{
    public string DisplayName => api.Session?.DisplayName ?? string.Empty;

#if DEBUG
    public bool ShowTestApproval { get; } = true;
#else
    public bool ShowTestApproval { get; }
#endif

    [ObservableProperty]
    public partial string? TestResult { get; set; }

    /// <summary>Development only: try the approval dialog as the current user before the POS exists.</summary>
    [RelayCommand]
    private async Task TestApprovalAsync()
    {
        var id = await approvals.RequestAsync("pos.line.void", LocalizationManager.Instance["Perm_pos_line_void"], requireReason: true)
            .ConfigureAwait(true);
        TestResult = id switch
        {
            null => "✗",
            { } g when g == Guid.Empty => "✓ (direct)",
            { } g => $"✓ {g}",
        };
    }
}

public partial class DashboardView
{
    public DashboardView() => InitializeComponent();
}
