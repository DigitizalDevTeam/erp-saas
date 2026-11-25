using CommunityToolkit.Mvvm.ComponentModel;
using ErpPos.Desktop.Services;

namespace ErpPos.Desktop.Pages;

/// <summary>Home page. Role-based widgets (sales, cash, stock alerts, approvals) arrive with their modules (Phase 8).</summary>
public sealed partial class DashboardViewModel(IdentityApi api) : ObservableObject
{
    public string DisplayName => api.Session?.DisplayName ?? string.Empty;
}

public partial class DashboardView
{
    public DashboardView() => InitializeComponent();
}
