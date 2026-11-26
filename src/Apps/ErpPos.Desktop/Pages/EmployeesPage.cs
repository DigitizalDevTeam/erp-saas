using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Hrm.Contracts;
using ErpPos.Identity.Contracts;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Employees (HRM employee core): list with search on the left, the employee form on the right
/// (personal, job, bank, documents); setup tabs for departments, job titles and document types.
/// </summary>
public sealed partial class EmployeesViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    // ---- lists for the form -----------------------------------------------------------------

    public ObservableCollection<EmployeeSummary> Employees { get; } = [];

    public ObservableCollection<BranchSummary> Branches { get; } = [];

    public ObservableCollection<OptionItem> DepartmentOptions { get; } = [];

    public ObservableCollection<OptionItem> DesignationOptions { get; } = [];

    public ObservableCollection<OptionItem> UserOptions { get; } = [];

    public IReadOnlyList<OptionItem> Genders { get; } =
        [new(null, "Gender_NotSet", 0), new(null, "Gender_Male", 1), new(null, "Gender_Female", 2)];

    public bool CanManage => api.PermissionLevel(HrmPermissions.Manage) != PermissionMode.None;

    public bool CanSetup => api.PermissionLevel(HrmPermissions.Setup) != PermissionMode.None;

    [ObservableProperty]
    public partial string? Search { get; set; }

    [ObservableProperty]
    public partial bool IncludeInactive { get; set; }

    [ObservableProperty]
    public partial EmployeeSummary? SelectedEmployee { get; set; }

    /// <summary>True while the form shows something (an employee or a new one).</summary>
    [ObservableProperty]
    public partial bool HasForm { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    // ---- form fields ------------------------------------------------------------------------

    private Guid? _editingId;
    private List<DesignationDto> _allDesignations = [];

    [ObservableProperty]
    public partial string? Code { get; set; }

    [ObservableProperty]
    public partial string FullName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial DateTime? BirthDate { get; set; }

    [ObservableProperty]
    public partial OptionItem? Gender { get; set; }

    [ObservableProperty]
    public partial string? Phone { get; set; }

    [ObservableProperty]
    public partial string? Email { get; set; }

    [ObservableProperty]
    public partial string? Address { get; set; }

    [ObservableProperty]
    public partial string? TaxNumber { get; set; }

    [ObservableProperty]
    public partial string? SocialSecurityNumber { get; set; }

    [ObservableProperty]
    public partial string? IdDocumentNumber { get; set; }

    [ObservableProperty]
    public partial double Dependants { get; set; }

    [ObservableProperty]
    public partial BranchSummary? Branch { get; set; }

    [ObservableProperty]
    public partial OptionItem? Department { get; set; }

    [ObservableProperty]
    public partial OptionItem? Designation { get; set; }

    [ObservableProperty]
    public partial DateTime? HireDate { get; set; }

    [ObservableProperty]
    public partial DateTime? LeaveDate { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; } = true;

    [ObservableProperty]
    public partial OptionItem? LinkedUser { get; set; }

    [ObservableProperty]
    public partial string? BiometricId { get; set; }

    [ObservableProperty]
    public partial string? BankName { get; set; }

    [ObservableProperty]
    public partial string? BankBranch { get; set; }

    [ObservableProperty]
    public partial string? AccountHolder { get; set; }

    [ObservableProperty]
    public partial string? AccountNumber { get; set; }

    [ObservableProperty]
    public partial string? Nib { get; set; }

    [ObservableProperty]
    public partial string? Notes { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMissingDocuments))]
    public partial string? MissingDocuments { get; set; }

    public bool HasMissingDocuments => !string.IsNullOrEmpty(MissingDocuments);

    /// <summary>Documents exist only for saved employees.</summary>
    [ObservableProperty]
    public partial bool IsSaved { get; set; }

    // ---- documents --------------------------------------------------------------------------

    public ObservableCollection<EmployeeDocumentDto> Documents { get; } = [];

    public ObservableCollection<DocumentTypeDto> UploadTypes { get; } = [];

    [ObservableProperty]
    public partial DocumentTypeDto? UploadType { get; set; }

    [ObservableProperty]
    public partial DateTime? UploadExpires { get; set; }

    // ---- setup tabs ---------------------------------------------------------------------------

    public ObservableCollection<SetupRow> DepartmentRows { get; } = [];

    public ObservableCollection<SetupRow> DesignationRows { get; } = [];

    public ObservableCollection<SetupRow> DocumentTypeRows { get; } = [];

    public void OnActivated()
    {
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(CanSetup));
        LoadCommand.Execute(null);
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            Branches.Clear();
            (await api.ListBranchesAsync().ConfigureAwait(true)).ForEach(Branches.Add);

            var departments = await api.GetAsync<List<DepartmentDto>>(HrmApi.Departments).ConfigureAwait(true) ?? [];
            _allDesignations = await api.GetAsync<List<DesignationDto>>(HrmApi.Designations).ConfigureAwait(true) ?? [];
            var types = await api.GetAsync<List<DocumentTypeDto>>(HrmApi.DocumentTypes).ConfigureAwait(true) ?? [];

            DepartmentOptions.Clear();
            DepartmentOptions.Add(OptionItem.None());
            departments.Where(d => d.IsActive).ToList().ForEach(d => DepartmentOptions.Add(new OptionItem(d.Id, d.Name)));
            UploadTypes.Clear();
            types.Where(t => t.IsActive).ToList().ForEach(UploadTypes.Add);
            UploadType ??= UploadTypes.FirstOrDefault();

            UserOptions.Clear();
            UserOptions.Add(OptionItem.None());
            if (api.HasRole("admin"))
            {
                (await api.ListUsersAsync().ConfigureAwait(true)).ForEach(u => UserOptions.Add(new OptionItem(u.Id, u.DisplayName)));
            }

            DepartmentRows.Clear();
            departments.ForEach(d => DepartmentRows.Add(SetupRow.ForDepartment(d)));
            DesignationRows.Clear();
            _allDesignations.ForEach(d => DesignationRows.Add(SetupRow.ForDesignation(d, DepartmentOptions)));
            DocumentTypeRows.Clear();
            types.ForEach(t => DocumentTypeRows.Add(SetupRow.ForDocumentType(t)));

            await SearchEmployeesAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task SearchEmployeesAsync()
    {
        var query = $"?includeInactive={IncludeInactive.ToString().ToLowerInvariant()}";
        if (!string.IsNullOrWhiteSpace(Search))
        {
            query += "&q=" + Uri.EscapeDataString(Search.Trim());
        }

        try
        {
            var keep = SelectedEmployee?.Id;
            Employees.Clear();
            (await api.GetAsync<List<EmployeeSummary>>(HrmApi.Employees + query).ConfigureAwait(true) ?? []).ForEach(Employees.Add);
            if (keep is { } id && Employees.FirstOrDefault(e => e.Id == id) is { } again)
            {
                SelectedEmployee = again;
            }
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    partial void OnIncludeInactiveChanged(bool value) => SearchEmployeesCommand.Execute(null);

    partial void OnDepartmentChanged(OptionItem? value)
    {
        // Job titles of the chosen department plus the ones that belong to no department.
        var keep = Designation?.Id;
        DesignationOptions.Clear();
        DesignationOptions.Add(OptionItem.None());
        foreach (var d in _allDesignations.Where(d => d.IsActive && (d.DepartmentId is null || d.DepartmentId == value?.Id)))
        {
            DesignationOptions.Add(new OptionItem(d.Id, d.Name));
        }

        Designation = DesignationOptions.FirstOrDefault(o => o.Id == keep) ?? DesignationOptions[0];
    }

    partial void OnSelectedEmployeeChanged(EmployeeSummary? value)
    {
        if (value is not null && value.Id != _editingId)
        {
            _ = OpenAsync(value.Id);
        }
    }

    private async Task OpenAsync(Guid id)
    {
        try
        {
            var e = await api.GetAsync<EmployeeDto>(HrmApi.Employee(id)).ConfigureAwait(true);
            if (e is null)
            {
                return;
            }

            _editingId = e.Id;
            (Code, FullName, Phone, Email, Address) = (e.Code, e.FullName, e.Phone, e.Email, e.Address);
            BirthDate = e.BirthDate?.ToDateTime(TimeOnly.MinValue);
            Gender = Genders.FirstOrDefault(g => g.Value == e.Gender) ?? Genders[0];
            (TaxNumber, SocialSecurityNumber, IdDocumentNumber, Dependants) = (e.TaxNumber, e.SocialSecurityNumber, e.IdDocumentNumber, e.Dependants);
            Branch = Branches.FirstOrDefault(b => b.Id == e.BranchId);
            Department = DepartmentOptions.FirstOrDefault(d => d.Id == e.DepartmentId) ?? DepartmentOptions[0];
            OnDepartmentChanged(Department);
            Designation = DesignationOptions.FirstOrDefault(d => d.Id == e.DesignationId) ?? DesignationOptions[0];
            HireDate = e.HireDate.ToDateTime(TimeOnly.MinValue);
            LeaveDate = e.LeaveDate?.ToDateTime(TimeOnly.MinValue);
            IsActive = e.IsActive;
            LinkedUser = UserOptions.FirstOrDefault(u => u.Id == e.UserId) ?? UserOptions[0];
            (BiometricId, BankName, BankBranch, AccountHolder, AccountNumber, Nib, Notes) =
                (e.BiometricId, e.BankName, e.BankBranch, e.AccountHolder, e.AccountNumber, e.Nib, e.Notes);
            MissingDocuments = e.MissingDocumentTypes.Count == 0 ? null : string.Join(", ", e.MissingDocumentTypes);
            IsSaved = true;
            HasForm = true;
            Message = null;
            await LoadDocumentsAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private void AddEmployee()
    {
        _editingId = null;
        SelectedEmployee = null;
        (Code, FullName, Phone, Email, Address, TaxNumber, SocialSecurityNumber, IdDocumentNumber) = (null, string.Empty, null, null, null, null, null, null);
        (BirthDate, Gender, Dependants) = (null, Genders[0], 0);
        Branch = Branches.FirstOrDefault();
        Department = DepartmentOptions.FirstOrDefault();
        Designation = DesignationOptions.FirstOrDefault();
        (HireDate, LeaveDate, IsActive) = (DateTime.Today, null, true);
        LinkedUser = UserOptions.FirstOrDefault();
        (BiometricId, BankName, BankBranch, AccountHolder, AccountNumber, Nib, Notes, MissingDocuments) = (null, null, null, null, null, null, null, null);
        Documents.Clear();
        IsSaved = false;
        HasForm = true;
        Message = null;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var t = LocalizationManager.Instance;
        if (Branch is null || HireDate is null)
        {
            Show(t["Hrm_Err_employee_branch"], error: true);
            return;
        }

        var request = new SaveEmployeeRequest(
            Code, FullName, ToDate(BirthDate), Gender?.Value ?? 0, Phone, Email, Address, TaxNumber, SocialSecurityNumber,
            IdDocumentNumber, (int)Dependants, Branch.Id, Department?.Id, Designation?.Id, ToDate(HireDate)!.Value, ToDate(LeaveDate),
            IsActive, LinkedUser?.Id, BiometricId, BankName, BankBranch, AccountHolder, AccountNumber, Nib, Notes);
        var isNew = _editingId is null;
        var route = isNew ? HrmApi.Employees : HrmApi.Employee(_editingId!.Value);
        var result = await RunAsync(api.SendJsonAsync<HrmResult>(isNew ? HttpMethod.Post : HttpMethod.Put, route, request)).ConfigureAwait(true);
        if (result?.Id is { } id)
        {
            _editingId = null; // force a reload of the saved values (number, cleaned fields)
            await SearchEmployeesAsync().ConfigureAwait(true);
            SelectedEmployee = Employees.FirstOrDefault(e => e.Id == id);
            if (SelectedEmployee is null)
            {
                await OpenAsync(id).ConfigureAwait(true);
            }

            Show(t["Users_Saved"], error: false);
        }
    }

    // ---- documents --------------------------------------------------------------------------

    private async Task LoadDocumentsAsync()
    {
        Documents.Clear();
        if (_editingId is { } id)
        {
            (await api.GetAsync<List<EmployeeDocumentDto>>(HrmApi.Documents(id)).ConfigureAwait(true) ?? []).ForEach(Documents.Add);
        }
    }

    [RelayCommand]
    private async Task UploadAsync()
    {
        if (_editingId is not { } id || UploadType is null)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "PDF / PNG / JPEG|*.pdf;*.png;*.jpg;*.jpeg" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var info = new FileInfo(dialog.FileName);
        if (info.Length > 5 * 1024 * 1024)
        {
            Show(LocalizationManager.Instance["Hrm_Err_document_size"], error: true);
            return;
        }

        var bytes = await File.ReadAllBytesAsync(dialog.FileName).ConfigureAwait(true);
        var request = new UploadEmployeeDocumentRequest(UploadType.Id, info.Name, Convert.ToBase64String(bytes), ToDate(UploadExpires));
        if (await RunAsync(api.SendJsonAsync<HrmResult>(HttpMethod.Post, HrmApi.Documents(id), request)).ConfigureAwait(true) is { Success: true })
        {
            UploadExpires = null;
            await OpenAsync(id).ConfigureAwait(true);
        }
    }

    /// <summary>Opens the document with the PC's default viewer (a temp copy).</summary>
    [RelayCommand]
    private async Task OpenDocumentAsync(EmployeeDocumentDto? doc)
    {
        if (_editingId is not { } id || doc is null)
        {
            return;
        }

        var bytes = await api.GetBytesAsync(HrmApi.Document(id, doc.Id)).ConfigureAwait(true);
        if (bytes is null)
        {
            Show(LocalizationManager.Instance["Common_Error"], error: true);
            return;
        }

        var folder = Path.Combine(Path.GetTempPath(), "ErpPos", "documents");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, doc.Id.ToString("N")[..8] + "-" + Path.GetFileName(doc.FileName));
        await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(true);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }

    [RelayCommand]
    private async Task RemoveDocumentAsync(EmployeeDocumentDto? doc)
    {
        if (_editingId is not { } id || doc is null)
        {
            return;
        }

        if (await RunAsync(api.SendJsonAsync<HrmResult>(HttpMethod.Delete, HrmApi.Document(id, doc.Id), new { })).ConfigureAwait(true) is { Success: true })
        {
            await OpenAsync(id).ConfigureAwait(true);
        }
    }

    // ---- setup tabs ---------------------------------------------------------------------------

    [RelayCommand]
    private void AddDepartment() => DepartmentRows.Insert(0, SetupRow.ForDepartment(new DepartmentDto(Guid.Empty, string.Empty, true, 0)));

    [RelayCommand]
    private void AddDesignation() => DesignationRows.Insert(0, SetupRow.ForDesignation(new DesignationDto(Guid.Empty, string.Empty, null, null, true), DepartmentOptions));

    [RelayCommand]
    private void AddDocumentType() => DocumentTypeRows.Insert(0, SetupRow.ForDocumentType(new DocumentTypeDto(Guid.Empty, string.Empty, false, true)));

    [RelayCommand]
    private async Task SaveSetupAsync(SetupRow? row)
    {
        if (row is null)
        {
            return;
        }

        var isNew = row.Id == Guid.Empty;
        object body = row.Kind switch
        {
            SetupKind.Department => new SaveDepartmentRequest(row.Name, row.IsActive),
            SetupKind.Designation => new SaveDesignationRequest(row.Name, row.Department?.Id, row.IsActive),
            _ => new SaveDocumentTypeRequest(row.Name, row.IsRequired, row.IsActive),
        };
        var route = row.Kind switch
        {
            SetupKind.Department => HrmApi.Departments,
            SetupKind.Designation => HrmApi.Designations,
            _ => HrmApi.DocumentTypes,
        };
        if (!isNew)
        {
            route += "/" + row.Id;
        }

        if (await RunAsync(api.SendJsonAsync<HrmResult>(isNew ? HttpMethod.Post : HttpMethod.Put, route, body)).ConfigureAwait(true) is { Success: true })
        {
            await LoadAsync().ConfigureAwait(true);
            Show(LocalizationManager.Instance["Users_Saved"], error: false);
        }
    }

    // ---- helpers ----------------------------------------------------------------------------

    private async Task<HrmResult?> RunAsync(Task<HrmResult?> call)
    {
        var t = LocalizationManager.Instance;
        try
        {
            var result = await call.ConfigureAwait(true);
            if (result is { Success: true })
            {
                return result;
            }

            var text = t["Hrm_Err_" + (result?.ErrorCode ?? "failed").Replace('.', '_')];
            Show(text.StartsWith('[') ? result?.ErrorMessage ?? t["Common_Error"] : text, error: true);
            return result;
        }
        catch (HttpRequestException)
        {
            Show(t["Server_Unreachable"], error: true);
            return null;
        }
    }

    private void Show(string text, bool error)
    {
        Message = text;
        MessageIsError = error;
    }

    private static DateOnly? ToDate(DateTime? value) => value is { } v ? DateOnly.FromDateTime(v) : null;
}

/// <summary>A choice in a combo box: an id (departments, users), or a number (gender), with a text key or plain text.</summary>
public sealed record OptionItem(Guid? Id, string Text, int Value = 0)
{
    public static OptionItem None() => new(null, "Common_None");

    /// <summary>Translated when <see cref="Text"/> is a text key.</summary>
    public string Label
    {
        get
        {
            var t = LocalizationManager.Instance[Text];
            return t.StartsWith('[') ? Text : t;
        }
    }

    public override string ToString() => Label;
}

public enum SetupKind
{
    Department,
    Designation,
    DocumentType,
}

/// <summary>An editable row on the setup tabs.</summary>
public sealed partial class SetupRow : ObservableObject
{
    private SetupRow(SetupKind kind, Guid id, string name, bool isActive)
    {
        Kind = kind;
        Id = id;
        Name = name;
        IsActive = isActive;
    }

    public SetupKind Kind { get; }

    public Guid Id { get; }

    public int Employees { get; private init; }

    public IReadOnlyList<OptionItem> DepartmentChoices { get; private init; } = [];

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    [ObservableProperty]
    public partial bool IsRequired { get; set; }

    [ObservableProperty]
    public partial OptionItem? Department { get; set; }

    public static SetupRow ForDepartment(DepartmentDto d) => new(SetupKind.Department, d.Id, d.Name, d.IsActive) { Employees = d.Employees };

    public static SetupRow ForDesignation(DesignationDto d, IEnumerable<OptionItem> departments)
    {
        var choices = departments.ToList();
        return new SetupRow(SetupKind.Designation, d.Id, d.Name, d.IsActive)
        {
            DepartmentChoices = choices,
            Department = choices.FirstOrDefault(c => c.Id == d.DepartmentId) ?? choices.FirstOrDefault(),
        };
    }

    public static SetupRow ForDocumentType(DocumentTypeDto t) => new(SetupKind.DocumentType, t.Id, t.Name, t.IsActive) { IsRequired = t.IsRequired };
}

public partial class EmployeesView
{
    public EmployeesView() => InitializeComponent();
}
