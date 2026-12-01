using ErpPos.SharedKernel;

namespace ErpPos.Hrm.Domain;

/// <summary>
/// A person who works for the company (PLAN: employee core in Phase 0, because fixed assets,
/// treasury advances and payroll point at employees). Payroll fields come with Phase 7.
/// </summary>
public sealed class Employee : Entity
{
    private Employee()
    {
    }

    public Employee(string code, string fullName, Guid branchId, DateOnly hireDate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        Code = code.Trim();
        Rename(fullName);
        BranchId = branchId;
        HireDate = hireDate;
        IsActive = true;
    }

    /// <summary>Employee number from the "employee" series (EMP00001), unique.</summary>
    public string Code { get; private set; } = string.Empty;

    public string FullName { get; private set; } = string.Empty;

    public void Rename(string fullName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullName);
        FullName = fullName.Trim();
    }

    // ---- personal ---------------------------------------------------------------------------

    public DateOnly? BirthDate { get; set; }

    public Gender Gender { get; set; }

    public string? Phone { get; set; }

    public string? Email { get; set; }

    public string? Address { get; set; }

    /// <summary>NUIT (Mozambique tax number, 9 digits).</summary>
    public string? TaxNumber { get; set; }

    /// <summary>INSS (social security) number.</summary>
    public string? SocialSecurityNumber { get; set; }

    /// <summary>BI / passport / DIRE number.</summary>
    public string? IdDocumentNumber { get; set; }

    /// <summary>Number of dependants (IRPS withholding uses it in payroll).</summary>
    public int Dependants { get; set; }

    // ---- job --------------------------------------------------------------------------------

    public Guid BranchId { get; set; }

    public Guid? DepartmentId { get; set; }

    public Guid? DesignationId { get; set; }

    public DateOnly HireDate { get; set; }

    /// <summary>Last working day; set when the employee leaves (the record is kept).</summary>
    public DateOnly? LeaveDate { get; set; }

    public bool IsActive { get; set; }

    /// <summary>The login user of this employee, when they use the app (one employee per user).</summary>
    public Guid? UserId { get; set; }

    /// <summary>Id on the attendance (biometric) device.</summary>
    public string? BiometricId { get; set; }

    // ---- bank -------------------------------------------------------------------------------

    public string? BankName { get; set; }

    public string? BankBranch { get; set; }

    public string? AccountHolder { get; set; }

    public string? AccountNumber { get; set; }

    /// <summary>NIB (Mozambique bank identification number, 21 digits) or IBAN.</summary>
    public string? Nib { get; set; }

    /// <summary>Monthly basic salary.</summary>
    public decimal BasicSalary { get; set; }

    /// <summary>Cost centre the salary is charged to (accounting).</summary>
    public Guid? CostCentreId { get; set; }

    /// <summary>The company pays this employee's INSS share too (erp-saas inss_employer_pays_all).</summary>
    public bool InssCompanyPaysAll { get; set; }

    /// <summary>Office hours, weekly shifts or flexible (attendance).</summary>
    public WorkSchedule WorkSchedule { get; set; }

    /// <summary>Own office hours; null = the company hours.</summary>
    public TimeOnly? WorkStart { get; set; }

    public TimeOnly? WorkEnd { get; set; }

    /// <summary>Minutes after the start before counting late.</summary>
    public int GraceMinutes { get; set; }

    public string? Notes { get; set; }
}

public enum Gender
{
    NotSet = 0,
    Male = 1,
    Female = 2,
}

/// <summary>A department (e.g. Kitchen, Sales, Accounts).</summary>
public sealed class Department : Entity
{
    private Department()
    {
    }

    public Department(string name)
    {
        Rename(name);
        IsActive = true;
    }

    public string Name { get; private set; } = string.Empty;

    public bool IsActive { get; set; }

    public void Rename(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }
}

/// <summary>A job title (e.g. Cashier, Chef), optionally belonging to a department.</summary>
public sealed class Designation : Entity
{
    private Designation()
    {
    }

    public Designation(string name, Guid? departmentId)
    {
        Rename(name);
        DepartmentId = departmentId;
        IsActive = true;
    }

    public string Name { get; private set; } = string.Empty;

    public Guid? DepartmentId { get; set; }

    public bool IsActive { get; set; }

    public void Rename(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }
}

/// <summary>A kind of employee document (contract, BI copy, NUIT card…), optionally required.</summary>
public sealed class EmployeeDocumentType : Entity
{
    private EmployeeDocumentType()
    {
    }

    public EmployeeDocumentType(string name, bool isRequired)
    {
        Rename(name);
        IsRequired = isRequired;
        IsActive = true;
    }

    public string Name { get; private set; } = string.Empty;

    /// <summary>Every active employee should have one; missing ones are listed on the employee.</summary>
    public bool IsRequired { get; set; }

    public bool IsActive { get; set; }

    public void Rename(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }
}

/// <summary>An uploaded file for an employee (stored in the server's file store).</summary>
public sealed class EmployeeDocument : Entity
{
    private EmployeeDocument()
    {
    }

    public EmployeeDocument(Guid employeeId, Guid documentTypeId, string storedFile, string originalName, string contentType, long sizeBytes)
    {
        EmployeeId = employeeId;
        DocumentTypeId = documentTypeId;
        StoredFile = storedFile;
        OriginalName = originalName;
        ContentType = contentType;
        SizeBytes = sizeBytes;
    }

    public Guid EmployeeId { get; private set; }

    public Guid DocumentTypeId { get; private set; }

    /// <summary>File name in the server's file store.</summary>
    public string StoredFile { get; private set; } = string.Empty;

    public string OriginalName { get; private set; } = string.Empty;

    public string ContentType { get; private set; } = string.Empty;

    public long SizeBytes { get; private set; }

    /// <summary>For documents that expire (work permit, BI).</summary>
    public DateOnly? ExpiresOn { get; set; }
}
