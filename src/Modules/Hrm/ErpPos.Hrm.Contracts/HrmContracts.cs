namespace ErpPos.Hrm.Contracts;

public static class HrmApi
{
    /// <summary>GET list (q, branchId, departmentId, includeInactive) / POST create.</summary>
    public const string Employees = "/api/v1/hrm/employees";

    /// <summary>GET / PUT one employee: Employees + "/{id}".</summary>
    public static string Employee(Guid id) => $"{Employees}/{id}";

    /// <summary>GET list / POST upload: documents of one employee.</summary>
    public static string Documents(Guid employeeId) => $"{Employees}/{employeeId}/documents";

    /// <summary>GET file / DELETE one document.</summary>
    public static string Document(Guid employeeId, Guid documentId) => $"{Employees}/{employeeId}/documents/{documentId}";

    public const string Departments = "/api/v1/hrm/departments";
    public const string Designations = "/api/v1/hrm/designations";
    public const string DocumentTypes = "/api/v1/hrm/document-types";

    /// <summary>Short active-employee list for pickers in other modules (assets, treasury, POS).</summary>
    public const string Lookup = "/api/v1/hrm/employees/lookup";
}

public static class HrmPermissions
{
    public const string View = "hrm.employees.view";
    public const string Manage = "hrm.employees.manage";

    /// <summary>Departments, designations, document types.</summary>
    public const string Setup = "hrm.setup.manage";
}

public sealed record EmployeeSummary(
    Guid Id, string Code, string FullName, Guid BranchId, string? BranchName, string? Department, string? Designation,
    string? Phone, bool IsActive, int MissingDocuments);

/// <param name="Gender">0 not set, 1 male, 2 female.</param>
public sealed record EmployeeDto(
    Guid Id,
    string Code,
    string FullName,
    DateOnly? BirthDate,
    int Gender,
    string? Phone,
    string? Email,
    string? Address,
    string? TaxNumber,
    string? SocialSecurityNumber,
    string? IdDocumentNumber,
    int Dependants,
    Guid BranchId,
    Guid? DepartmentId,
    Guid? DesignationId,
    DateOnly HireDate,
    DateOnly? LeaveDate,
    bool IsActive,
    Guid? UserId,
    string? BiometricId,
    string? BankName,
    string? BankBranch,
    string? AccountHolder,
    string? AccountNumber,
    string? Nib,
    string? Notes,
    IReadOnlyList<string> MissingDocumentTypes);

/// <summary>Create / update. An empty <see cref="Code"/> on create takes the next number of the "employee" series.</summary>
public sealed record SaveEmployeeRequest(
    string? Code,
    string FullName,
    DateOnly? BirthDate,
    int Gender,
    string? Phone,
    string? Email,
    string? Address,
    string? TaxNumber,
    string? SocialSecurityNumber,
    string? IdDocumentNumber,
    int Dependants,
    Guid BranchId,
    Guid? DepartmentId,
    Guid? DesignationId,
    DateOnly HireDate,
    DateOnly? LeaveDate,
    bool IsActive,
    Guid? UserId,
    string? BiometricId,
    string? BankName,
    string? BankBranch,
    string? AccountHolder,
    string? AccountNumber,
    string? Nib,
    string? Notes);

public sealed record DepartmentDto(Guid Id, string Name, bool IsActive, int Employees);

public sealed record SaveDepartmentRequest(string Name, bool IsActive);

public sealed record DesignationDto(Guid Id, string Name, Guid? DepartmentId, string? Department, bool IsActive);

public sealed record SaveDesignationRequest(string Name, Guid? DepartmentId, bool IsActive);

public sealed record DocumentTypeDto(Guid Id, string Name, bool IsRequired, bool IsActive);

public sealed record SaveDocumentTypeRequest(string Name, bool IsRequired, bool IsActive);

public sealed record EmployeeDocumentDto(Guid Id, Guid DocumentTypeId, string DocumentType, string FileName, string ContentType, long SizeBytes, DateOnly? ExpiresOn, DateTime UploadedAtUtc);

/// <summary>Upload: PDF, PNG or JPEG, base64, max 5 MB.</summary>
public sealed record UploadEmployeeDocumentRequest(Guid DocumentTypeId, string FileName, string Base64, DateOnly? ExpiresOn);

public sealed record EmployeeLookup(Guid Id, string Code, string FullName, Guid BranchId);

public sealed record HrmResult(bool Success, string? ErrorCode, string? ErrorMessage, Guid? Id = null)
{
    public static HrmResult Ok(Guid? id = null) => new(true, null, null, id);

    public static HrmResult Fail(string code, string message) => new(false, code, message);
}

/// <summary>For other modules: who is an employee (fixed assets, treasury advances, POS commissions).</summary>
public interface IEmployeeDirectory
{
    Task<EmployeeLookup?> FindAsync(Guid employeeId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EmployeeLookup>> ListActiveAsync(Guid? branchId = null, CancellationToken cancellationToken = default);
}
