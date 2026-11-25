using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Approvals;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Roles & permissions (admin): per role, each action is No / With approval / Yes
/// (LOGIN-POS-SECURITY §3.5). The Administrator role always has everything and is read-only.
/// </summary>
public sealed partial class RolesViewModel(IdentityApi api, ApprovalPrompt approvals) : ObservableObject, IPageActivated
{
    private List<PermissionDefinition> _catalogue = [];

    public ObservableCollection<RoleSummary> Roles { get; } = [];

    public ObservableCollection<PermissionRow> Rows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAdminRole), nameof(HasRole))]
    public partial RoleSummary? SelectedRole { get; set; }

    public bool IsAdminRole => SelectedRole?.Code == "admin";

    public bool HasRole => SelectedRole is not null;

    [ObservableProperty]
    public partial string? Message { get; set; }

#if DEBUG
    public bool ShowTestApproval { get; } = true;
#else
    public bool ShowTestApproval { get; }
#endif

    public void OnActivated() => LoadCommand.Execute(null);

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            _catalogue = await api.GetPermissionCatalogueAsync().ConfigureAwait(true);
            var roles = await api.ListRolesAsync().ConfigureAwait(true);
            Roles.Clear();
            roles.ForEach(Roles.Add);
            SelectedRole ??= Roles.FirstOrDefault(r => r.Code == "cashier") ?? Roles.FirstOrDefault();
        }
        catch (HttpRequestException)
        {
            Message = LocalizationManager.Instance["Server_Unreachable"];
        }
    }

    partial void OnSelectedRoleChanged(RoleSummary? value)
    {
        if (value is not null)
        {
            LoadRoleCommand.Execute(value.Id);
        }
    }

    [RelayCommand]
    private async Task LoadRoleAsync(Guid roleId)
    {
        Message = null;
        var levels = await api.GetRolePermissionsAsync(roleId).ConfigureAwait(true);
        Rows.Clear();
        foreach (var p in _catalogue)
        {
            var mode = levels.FirstOrDefault(l => l.Code == p.Code)?.Mode ?? PermissionMode.None;
            Rows.Add(new PermissionRow(p, mode, editable: !IsAdminRole));
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (SelectedRole is null || IsAdminRole)
        {
            return;
        }

        var result = await api.SaveRolePermissionsAsync(
            SelectedRole.Id, Rows.Select(r => new RolePermissionLevel(r.Definition.Code, r.Selected.Mode)).ToList()).ConfigureAwait(true);
        Message = result.Success ? LocalizationManager.Instance["Users_Saved"] : LocalizationManager.Instance["Common_Error"];
    }

    /// <summary>Development only: try the approval dialog before the POS exists.</summary>
    [RelayCommand]
    private async Task TestApprovalAsync()
    {
        var id = await approvals.RequestAsync("pos.line.void", LocalizationManager.Instance["Perm_pos_line_void"], requireReason: true)
            .ConfigureAwait(true);
        Message = id is null ? "—" : $"✓ {id}";
    }
}

/// <summary>One permission line in the matrix.</summary>
public sealed partial class PermissionRow : ObservableObject
{
    public PermissionRow(PermissionDefinition definition, PermissionMode mode, bool editable)
    {
        Definition = definition;
        IsEditable = editable;
        Options = definition.IsSensitive
            ? [new(PermissionMode.None, "Perm_Level_No"), new(PermissionMode.WithApproval, "Perm_Level_Approval"), new(PermissionMode.Direct, "Perm_Level_Yes")]
            : [new(PermissionMode.None, "Perm_Level_No"), new(PermissionMode.Direct, "Perm_Level_Yes")];
        Selected = Options.FirstOrDefault(o => o.Mode == mode) ?? Options[0];
    }

    public PermissionDefinition Definition { get; }

    public bool IsEditable { get; }

    public string LabelKey => "Perm_" + Definition.Code.Replace('.', '_');

    public string ModuleKey => "PermModule_" + Definition.Module;

    public IReadOnlyList<PermissionOption> Options { get; }

    [ObservableProperty]
    public partial PermissionOption Selected { get; set; }
}

public sealed record PermissionOption(PermissionMode Mode, string LabelKey);

public partial class RolesView
{
    public RolesView() => InitializeComponent();
}
