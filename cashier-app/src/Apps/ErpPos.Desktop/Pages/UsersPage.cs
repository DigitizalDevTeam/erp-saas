using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Identity.Contracts;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Users (admin): list on the left, form on the right. Users are created only here — there is no
/// sign-up. New users get a temporary PIN and choose their own at first login.
/// </summary>
public sealed partial class UsersViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    public ObservableCollection<UserSummary> Users { get; } = [];

    public ObservableCollection<RoleSummary> Roles { get; } = [];

    /// <summary>Branch checkboxes of the form.</summary>
    public ObservableCollection<BranchChoice> Branches { get; } = [];

    public IReadOnlyList<AppLanguage> Languages { get; } = LocalizationManager.Supported;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(IsNew), nameof(CanUnlock))]
    public partial UserSummary? SelectedUser { get; set; }

    /// <summary>True while the form shows a new, unsaved user.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(IsNew))]
    public partial bool CreatingNew { get; set; }

    public bool IsEditing => SelectedUser is not null || CreatingNew;

    public bool IsNew => CreatingNew;

    public bool CanUnlock => SelectedUser is { IsLocked: true };

    [ObservableProperty]
    public partial string FormName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial RoleSummary? FormRole { get; set; }

    [ObservableProperty]
    public partial AppLanguage? FormLanguage { get; set; }

    [ObservableProperty]
    public partial bool FormActive { get; set; } = true;

    [ObservableProperty]
    public partial bool FormShowOnLogin { get; set; } = true;

    /// <summary>Required for a new user; optional on edit (= reset PIN).</summary>
    [ObservableProperty]
    public partial string FormTemporaryPin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    public void OnActivated() => LoadCommand.Execute(null);

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var selectedId = SelectedUser?.Id;
            var users = await api.ListUsersAsync().ConfigureAwait(true);
            var roles = await api.ListRolesAsync().ConfigureAwait(true);
            var branches = await api.ListBranchesAsync().ConfigureAwait(true);

            Roles.Clear();
            roles.ForEach(Roles.Add);
            Branches.Clear();
            branches.ForEach(b => Branches.Add(new BranchChoice(b)));
            Users.Clear();
            users.ForEach(Users.Add);

            SelectedUser = Users.FirstOrDefault(u => u.Id == selectedId);
        }
        catch (HttpRequestException)
        {
            ShowError(LocalizationManager.Instance["Server_Unreachable"]);
        }
    }

    partial void OnSelectedUserChanged(UserSummary? value)
    {
        if (value is null)
        {
            return;
        }

        CreatingNew = false;
        FormName = value.DisplayName;
        FormRole = Roles.FirstOrDefault(r => r.Code == value.RoleCode);
        FormLanguage = Languages.FirstOrDefault(l => l.Code == value.Language);
        FormActive = value.IsActive;
        FormShowOnLogin = value.ShowOnLogin;
        FormTemporaryPin = string.Empty;
        foreach (var b in Branches)
        {
            b.IsSelected = value.BranchIds.Contains(b.Branch.Id);
        }

        Message = null;
    }

    [RelayCommand]
    private void NewUser()
    {
        SelectedUser = null;
        CreatingNew = true;
        FormName = string.Empty;
        FormRole = Roles.FirstOrDefault(r => r.Code == "cashier") ?? Roles.FirstOrDefault();
        FormLanguage = Languages.FirstOrDefault(l => l.Code == "en");
        FormActive = true;
        FormShowOnLogin = true;
        FormTemporaryPin = string.Empty;
        foreach (var b in Branches)
        {
            b.IsSelected = Branches.Count == 1;
        }

        Message = null;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var request = new SaveUserRequest(
            FormName,
            FormRole?.Code ?? string.Empty,
            Branches.Where(b => b.IsSelected).Select(b => b.Branch.Id).ToList(),
            FormActive,
            FormShowOnLogin,
            FormLanguage?.Code ?? "en",
            string.IsNullOrWhiteSpace(FormTemporaryPin) ? null : FormTemporaryPin.Trim());

        try
        {
            var result = CreatingNew
                ? await api.CreateUserAsync(request).ConfigureAwait(true)
                : await api.UpdateUserAsync(SelectedUser!.Id, request).ConfigureAwait(true);

            if (!result.Success)
            {
                ShowError(TranslateError(result));
                return;
            }

            var savedId = result.Id;
            CreatingNew = false;
            await LoadAsync().ConfigureAwait(true);
            SelectedUser = Users.FirstOrDefault(u => u.Id == savedId);
            ShowInfo(LocalizationManager.Instance["Users_Saved"]);
        }
        catch (HttpRequestException)
        {
            ShowError(LocalizationManager.Instance["Server_Unreachable"]);
        }
    }

    [RelayCommand]
    private async Task UnlockAsync()
    {
        if (SelectedUser is null)
        {
            return;
        }

        var result = await api.UnlockUserAsync(SelectedUser.Id).ConfigureAwait(true);
        if (result.Success)
        {
            await LoadAsync().ConfigureAwait(true);
            ShowInfo(LocalizationManager.Instance["Users_Unlocked"]);
        }
    }

    private static string TranslateError(CommandResult result)
    {
        var t = LocalizationManager.Instance;
        return result.ErrorCode switch
        {
            "pin.format" => t["Pin_Format"],
            "pin.trivial" => t["Pin_Trivial"],
            "user.name" => t["Users_ErrName"],
            "user.branches" => t["Users_ErrBranches"],
            "user.role" => t["Users_ErrRole"],
            "user.last_admin" => t["Users_ErrLastAdmin"],
            _ => result.ErrorMessage ?? t["Common_Error"],
        };
    }

    private void ShowError(string text)
    {
        Message = text;
        MessageIsError = true;
    }

    private void ShowInfo(string text)
    {
        Message = text;
        MessageIsError = false;
    }
}

/// <summary>A branch checkbox in the user form.</summary>
public sealed partial class BranchChoice(BranchSummary branch) : ObservableObject
{
    public BranchSummary Branch { get; } = branch;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public partial class UsersView
{
    public UsersView() => InitializeComponent();
}
