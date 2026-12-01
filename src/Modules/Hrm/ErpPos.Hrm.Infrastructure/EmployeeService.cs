using System.Text.RegularExpressions;
using ErpPos.Hrm.Contracts;
using ErpPos.Hrm.Domain;
using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Hrm.Infrastructure;

/// <summary>Employees, their documents, and the pickers other modules use.</summary>
public sealed partial class EmployeeService(ErpPosDbContext db, IDocumentNumbering numbering, IBranchDirectory branches, FileStore files, IClock clock)
{
    public const int MaxDocumentBytes = 5 * 1024 * 1024;

    // ---- list & detail ----------------------------------------------------------------------

    public async Task<IReadOnlyList<EmployeeSummary>> ListAsync(string? search, Guid? branchId, Guid? departmentId, bool includeInactive, CancellationToken ct = default)
    {
        var q = db.Set<Employee>().AsNoTracking().Where(e => !e.IsDeleted);
        if (!includeInactive)
        {
            q = q.Where(e => e.IsActive);
        }

        if (branchId is { } b)
        {
            q = q.Where(e => e.BranchId == b);
        }

        if (departmentId is { } d)
        {
            q = q.Where(e => e.DepartmentId == d);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(e => e.FullName.Contains(s) || e.Code.Contains(s) || (e.Phone != null && e.Phone.Contains(s)) || (e.TaxNumber != null && e.TaxNumber.Contains(s)));
        }

        var rows = await q.OrderBy(e => e.FullName).Take(1000).ToListAsync(ct).ConfigureAwait(false);
        var departments = await db.Set<Department>().AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        var designations = await db.Set<Designation>().AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        var branchNames = (await branches.ListActiveAsync(ct).ConfigureAwait(false)).ToDictionary(x => x.Id, x => x.Name);
        var missing = await MissingDocumentCountsAsync(rows.Select(r => r.Id).ToList(), ct).ConfigureAwait(false);

        return rows.Select(e => new EmployeeSummary(
                e.Id, e.Code, e.FullName, e.BranchId, branchNames.GetValueOrDefault(e.BranchId),
                e.DepartmentId is { } dep ? departments.GetValueOrDefault(dep) : null,
                e.DesignationId is { } des ? designations.GetValueOrDefault(des) : null,
                e.Phone, e.IsActive, e.IsActive ? missing.GetValueOrDefault(e.Id) : 0))
            .ToList();
    }

    public async Task<EmployeeDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var e = await db.Set<Employee>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct).ConfigureAwait(false);
        if (e is null)
        {
            return null;
        }

        var missing = await MissingDocumentTypesAsync(id, ct).ConfigureAwait(false);
        return new EmployeeDto(e.Id, e.Code, e.FullName, e.BirthDate, (int)e.Gender, e.Phone, e.Email, e.Address, e.TaxNumber,
            e.SocialSecurityNumber, e.IdDocumentNumber, e.Dependants, e.BranchId, e.DepartmentId, e.DesignationId, e.HireDate,
            e.LeaveDate, e.IsActive, e.UserId, e.BiometricId, e.BankName, e.BankBranch, e.AccountHolder, e.AccountNumber, e.Nib,
            e.Notes, missing);
    }

    // ---- create & update --------------------------------------------------------------------

    public async Task<HrmResult> SaveAsync(Guid? id, SaveEmployeeRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var error = await ValidateAsync(id, r, ct).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        Employee employee;
        if (id is null)
        {
            var code = string.IsNullOrWhiteSpace(r.Code)
                ? await numbering.NextAsync("employee", DateOnly.FromDateTime(clock.UtcNow.UtcDateTime), null, ct).ConfigureAwait(false)
                : r.Code.Trim().ToUpperInvariant();
            if (await db.Set<Employee>().AnyAsync(x => x.Code == code, ct).ConfigureAwait(false))
            {
                return HrmResult.Fail("employee.code_taken", "Another employee already has this number.");
            }

            employee = new Employee(code, r.FullName, r.BranchId, r.HireDate);
            db.Add(employee);
        }
        else
        {
            var found = await db.Set<Employee>().FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct).ConfigureAwait(false);
            if (found is null)
            {
                return HrmResult.Fail("employee.not_found", "Employee not found.");
            }

            employee = found;
            employee.Rename(r.FullName);
        }

        employee.BirthDate = r.BirthDate;
        employee.Gender = Enum.IsDefined(typeof(Gender), r.Gender) ? (Gender)r.Gender : Gender.NotSet;
        employee.Phone = Clean(r.Phone);
        employee.Email = Clean(r.Email);
        employee.Address = Clean(r.Address);
        employee.TaxNumber = Digits(r.TaxNumber);
        employee.SocialSecurityNumber = Clean(r.SocialSecurityNumber);
        employee.IdDocumentNumber = Clean(r.IdDocumentNumber)?.ToUpperInvariant();
        employee.Dependants = r.Dependants;
        employee.BranchId = r.BranchId;
        employee.DepartmentId = r.DepartmentId;
        employee.DesignationId = r.DesignationId;
        employee.HireDate = r.HireDate;
        employee.LeaveDate = r.LeaveDate;

        // Leaving ends employment; an active flag with a past leave date would be contradictory.
        employee.IsActive = r.IsActive && (r.LeaveDate is null || r.LeaveDate >= DateOnly.FromDateTime(clock.UtcNow.UtcDateTime));
        employee.UserId = r.UserId;
        employee.BiometricId = Clean(r.BiometricId);
        employee.BankName = Clean(r.BankName);
        employee.BankBranch = Clean(r.BankBranch);
        employee.AccountHolder = Clean(r.AccountHolder);
        employee.AccountNumber = Clean(r.AccountNumber);
        employee.Nib = Clean(r.Nib)?.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        employee.Notes = Clean(r.Notes);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(employee.Id);
    }

    private async Task<HrmResult?> ValidateAsync(Guid? id, SaveEmployeeRequest r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.FullName))
        {
            return HrmResult.Fail("employee.name", "Enter the employee's name.");
        }

        if (r.FullName.Trim().Length > 150)
        {
            return HrmResult.Fail("employee.name", "The name can have at most 150 characters.");
        }

        if (r.Code is { Length: > 20 })
        {
            return HrmResult.Fail("employee.code", "The number can have at most 20 characters.");
        }

        if (!(await branches.ListActiveAsync(ct).ConfigureAwait(false)).Any(b => b.Id == r.BranchId))
        {
            return HrmResult.Fail("employee.branch", "Choose the branch.");
        }

        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        if (r.BirthDate is { } birth && (birth > today.AddYears(-14) || birth < today.AddYears(-100)))
        {
            return HrmResult.Fail("employee.birth", "Check the date of birth.");
        }

        if (r.LeaveDate is { } leave && leave < r.HireDate)
        {
            return HrmResult.Fail("employee.leave_date", "The leave date can't be before the hire date.");
        }

        if (r.Dependants is < 0 or > 20)
        {
            return HrmResult.Fail("employee.dependants", "Check the number of dependants.");
        }

        if (Clean(r.Email) is { } email && !EmailPattern().IsMatch(email))
        {
            return HrmResult.Fail("employee.email", "Check the e-mail address.");
        }

        if (Digits(r.TaxNumber) is { } nuit && nuit.Length != 9)
        {
            return HrmResult.Fail("employee.nuit", "The NUIT has 9 digits.");
        }

        if (Clean(r.Nib)?.Replace(" ", string.Empty, StringComparison.Ordinal) is { } nib && (nib.Length is < 15 or > 34 || !nib.All(char.IsLetterOrDigit)))
        {
            return HrmResult.Fail("employee.nib", "Check the NIB / IBAN.");
        }

        if (r.DepartmentId is { } dep && !await db.Set<Department>().AnyAsync(x => x.Id == dep && !x.IsDeleted, ct).ConfigureAwait(false))
        {
            return HrmResult.Fail("employee.department", "Choose a department.");
        }

        if (r.DesignationId is { } des)
        {
            var designation = await db.Set<Designation>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == des && !x.IsDeleted, ct).ConfigureAwait(false);
            if (designation is null || (designation.DepartmentId is { } owner && r.DepartmentId is { } chosen && owner != chosen))
            {
                return HrmResult.Fail("employee.designation", "The job title doesn't belong to the department.");
            }
        }

        if (r.UserId is { } user && await db.Set<Employee>().AnyAsync(x => x.UserId == user && x.Id != id && !x.IsDeleted, ct).ConfigureAwait(false))
        {
            return HrmResult.Fail("employee.user_taken", "This user is already linked to another employee.");
        }

        return null;
    }

    // ---- documents --------------------------------------------------------------------------

    public async Task<IReadOnlyList<EmployeeDocumentDto>> ListDocumentsAsync(Guid employeeId, CancellationToken ct = default)
    {
        var types = await db.Set<EmployeeDocumentType>().AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        var docs = await db.Set<EmployeeDocument>().AsNoTracking()
            .Where(d => d.EmployeeId == employeeId && !d.IsDeleted).OrderBy(d => d.CreatedAtUtc).ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(d => new EmployeeDocumentDto(d.Id, d.DocumentTypeId, types.GetValueOrDefault(d.DocumentTypeId) ?? string.Empty,
            d.OriginalName, d.ContentType, d.SizeBytes, d.ExpiresOn, d.CreatedAtUtc)).ToList();
    }

    public async Task<HrmResult> UploadDocumentAsync(Guid employeeId, UploadEmployeeDocumentRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (!await db.Set<Employee>().AnyAsync(x => x.Id == employeeId && !x.IsDeleted, ct).ConfigureAwait(false))
        {
            return HrmResult.Fail("employee.not_found", "Employee not found.");
        }

        if (!await db.Set<EmployeeDocumentType>().AnyAsync(x => x.Id == r.DocumentTypeId && x.IsActive && !x.IsDeleted, ct).ConfigureAwait(false))
        {
            return HrmResult.Fail("document.type", "Choose the document type.");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(r.Base64);
        }
        catch (FormatException)
        {
            return HrmResult.Fail("document.invalid", "The file could not be read.");
        }

        if (bytes.Length > MaxDocumentBytes)
        {
            return HrmResult.Fail("document.size", "The file must be smaller than 5 MB.");
        }

        var (extension, contentType) = Sniff(bytes);
        if (extension is null)
        {
            return HrmResult.Fail("document.format", "Use a PDF, PNG or JPEG file.");
        }

        // The stored name is ours; the user's file name is only kept as a label.
        var stored = $"emp-{Ids.New():N}{extension}";
        await files.WriteAsync(stored, bytes, ct).ConfigureAwait(false);
        var original = Path.GetFileName(r.FileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(original))
        {
            original = "document" + extension;
        }

        var document = new EmployeeDocument(employeeId, r.DocumentTypeId, stored, original.Length > 200 ? original[^200..] : original, contentType!, bytes.Length)
        {
            ExpiresOn = r.ExpiresOn,
        };
        db.Add(document);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(document.Id);
    }

    public async Task<(byte[] Bytes, string ContentType, string FileName)?> ReadDocumentAsync(Guid employeeId, Guid documentId, CancellationToken ct = default)
    {
        var d = await db.Set<EmployeeDocument>().AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == documentId && x.EmployeeId == employeeId && !x.IsDeleted, ct).ConfigureAwait(false);
        if (d is null || !files.Exists(d.StoredFile))
        {
            return null;
        }

        return (await files.ReadAsync(d.StoredFile, ct).ConfigureAwait(false), d.ContentType, d.OriginalName);
    }

    /// <summary>Removes the document from the employee (soft delete: the file stays for the audit trail).</summary>
    public async Task<HrmResult> DeleteDocumentAsync(Guid employeeId, Guid documentId, CancellationToken ct = default)
    {
        var d = await db.Set<EmployeeDocument>().FirstOrDefaultAsync(x => x.Id == documentId && x.EmployeeId == employeeId && !x.IsDeleted, ct).ConfigureAwait(false);
        if (d is null)
        {
            return HrmResult.Fail("document.not_found", "Document not found.");
        }

        db.Remove(d);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(d.Id);
    }

    // ---- helpers ----------------------------------------------------------------------------

    private async Task<IReadOnlyList<string>> MissingDocumentTypesAsync(Guid employeeId, CancellationToken ct)
    {
        var have = await db.Set<EmployeeDocument>().Where(d => d.EmployeeId == employeeId && !d.IsDeleted)
            .Select(d => d.DocumentTypeId).Distinct().ToListAsync(ct).ConfigureAwait(false);
        return await db.Set<EmployeeDocumentType>().Where(t => t.IsRequired && t.IsActive && !t.IsDeleted && !have.Contains(t.Id))
            .OrderBy(t => t.Name).Select(t => t.Name).ToListAsync(ct).ConfigureAwait(false);
    }

    private async Task<Dictionary<Guid, int>> MissingDocumentCountsAsync(List<Guid> employeeIds, CancellationToken ct)
    {
        var required = await db.Set<EmployeeDocumentType>().Where(t => t.IsRequired && t.IsActive && !t.IsDeleted)
            .Select(t => t.Id).ToListAsync(ct).ConfigureAwait(false);
        if (required.Count == 0)
        {
            return [];
        }

        var have = await db.Set<EmployeeDocument>()
            .Where(d => employeeIds.Contains(d.EmployeeId) && !d.IsDeleted && required.Contains(d.DocumentTypeId))
            .Select(d => new { d.EmployeeId, d.DocumentTypeId }).Distinct().ToListAsync(ct).ConfigureAwait(false);
        var counts = have.GroupBy(h => h.EmployeeId).ToDictionary(g => g.Key, g => g.Count());
        return employeeIds.ToDictionary(id => id, id => required.Count - counts.GetValueOrDefault(id));
    }

    /// <summary>Recognises the file by its first bytes (never trust the name).</summary>
    private static (string? Extension, string? ContentType) Sniff(byte[] b) => b switch
    {
        [0x25, 0x50, 0x44, 0x46, ..] => (".pdf", "application/pdf"),
        [0x89, 0x50, 0x4E, 0x47, ..] => (".png", "image/png"),
        [0xFF, 0xD8, 0xFF, ..] => (".jpg", "image/jpeg"),
        _ => (null, null),
    };

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Digits(string? value) =>
        Clean(value) is { } v ? new string(v.Where(char.IsDigit).ToArray()) is { Length: > 0 } d ? d : v : null;

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();
}

/// <summary>Departments, job titles and document types (Employees → Setup).</summary>
public sealed class HrmSetupService(ErpPosDbContext db)
{
    public async Task<IReadOnlyList<DepartmentDto>> ListDepartmentsAsync(CancellationToken ct = default)
    {
        var counts = await db.Set<Employee>().Where(e => e.IsActive && !e.IsDeleted && e.DepartmentId != null)
            .GroupBy(e => e.DepartmentId!.Value).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct).ConfigureAwait(false);
        return (await db.Set<Department>().AsNoTracking().Where(d => !d.IsDeleted).OrderBy(d => d.Name).ToListAsync(ct).ConfigureAwait(false))
            .Select(d => new DepartmentDto(d.Id, d.Name, d.IsActive, counts.GetValueOrDefault(d.Id))).ToList();
    }

    public async Task<HrmResult> SaveDepartmentAsync(Guid? id, SaveDepartmentRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 80)
        {
            return HrmResult.Fail("setup.name", "Enter a name (up to 80 characters).");
        }

        var name = r.Name.Trim();
        if (await db.Set<Department>().AnyAsync(d => d.Name == name && d.Id != id && !d.IsDeleted, ct).ConfigureAwait(false))
        {
            return HrmResult.Fail("setup.name_taken", "This name is already used.");
        }

        Department row;
        if (id is null)
        {
            row = new Department(name);
            db.Add(row);
        }
        else
        {
            row = await db.Set<Department>().FirstAsync(d => d.Id == id, ct).ConfigureAwait(false);
            row.Rename(name);
        }

        row.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(row.Id);
    }

    public async Task<IReadOnlyList<DesignationDto>> ListDesignationsAsync(CancellationToken ct = default)
    {
        var departments = await db.Set<Department>().AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Name, ct).ConfigureAwait(false);
        return (await db.Set<Designation>().AsNoTracking().Where(d => !d.IsDeleted).OrderBy(d => d.Name).ToListAsync(ct).ConfigureAwait(false))
            .Select(d => new DesignationDto(d.Id, d.Name, d.DepartmentId, d.DepartmentId is { } dep ? departments.GetValueOrDefault(dep) : null, d.IsActive))
            .ToList();
    }

    public async Task<HrmResult> SaveDesignationAsync(Guid? id, SaveDesignationRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 80)
        {
            return HrmResult.Fail("setup.name", "Enter a name (up to 80 characters).");
        }

        if (r.DepartmentId is { } dep && !await db.Set<Department>().AnyAsync(d => d.Id == dep && !d.IsDeleted, ct).ConfigureAwait(false))
        {
            return HrmResult.Fail("employee.department", "Choose a department.");
        }

        var name = r.Name.Trim();
        if (await db.Set<Designation>().AnyAsync(d => d.Name == name && d.DepartmentId == r.DepartmentId && d.Id != id && !d.IsDeleted, ct).ConfigureAwait(false))
        {
            return HrmResult.Fail("setup.name_taken", "This name is already used.");
        }

        Designation row;
        if (id is null)
        {
            row = new Designation(name, r.DepartmentId);
            db.Add(row);
        }
        else
        {
            row = await db.Set<Designation>().FirstAsync(d => d.Id == id, ct).ConfigureAwait(false);
            row.Rename(name);
            row.DepartmentId = r.DepartmentId;
        }

        row.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(row.Id);
    }

    public async Task<IReadOnlyList<DocumentTypeDto>> ListDocumentTypesAsync(CancellationToken ct = default) =>
        (await db.Set<EmployeeDocumentType>().AsNoTracking().Where(d => !d.IsDeleted).OrderBy(d => d.Name).ToListAsync(ct).ConfigureAwait(false))
        .Select(d => new DocumentTypeDto(d.Id, d.Name, d.IsRequired, d.IsActive)).ToList();

    public async Task<HrmResult> SaveDocumentTypeAsync(Guid? id, SaveDocumentTypeRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 80)
        {
            return HrmResult.Fail("setup.name", "Enter a name (up to 80 characters).");
        }

        var name = r.Name.Trim();
        if (await db.Set<EmployeeDocumentType>().AnyAsync(d => d.Name == name && d.Id != id && !d.IsDeleted, ct).ConfigureAwait(false))
        {
            return HrmResult.Fail("setup.name_taken", "This name is already used.");
        }

        EmployeeDocumentType row;
        if (id is null)
        {
            row = new EmployeeDocumentType(name, r.IsRequired);
            db.Add(row);
        }
        else
        {
            row = await db.Set<EmployeeDocumentType>().FirstAsync(d => d.Id == id, ct).ConfigureAwait(false);
            row.Rename(name);
            row.IsRequired = r.IsRequired;
        }

        row.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return HrmResult.Ok(row.Id);
    }
}

public sealed class EmployeeDirectory(ErpPosDbContext db) : IEmployeeDirectory
{
    public async Task<EmployeeLookup?> FindAsync(Guid employeeId, CancellationToken cancellationToken = default) =>
        await db.Set<Employee>().AsNoTracking().Where(e => e.Id == employeeId && !e.IsDeleted)
            .Select(e => new EmployeeLookup(e.Id, e.Code, e.FullName, e.BranchId)).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<EmployeeLookup>> ListActiveAsync(Guid? branchId = null, CancellationToken cancellationToken = default) =>
        await db.Set<Employee>().AsNoTracking().Where(e => e.IsActive && !e.IsDeleted && (branchId == null || e.BranchId == branchId))
            .OrderBy(e => e.FullName).Select(e => new EmployeeLookup(e.Id, e.Code, e.FullName, e.BranchId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
}

public static class HrmModule
{
    public static IServiceCollection AddHrmModule(this IServiceCollection services)
    {
        services.AddSingleton<IModuleModel, HrmModel>();
        services.AddScoped<EmployeeService>();
        services.AddScoped<HrmSetupService>();
        services.AddScoped<PayrollService>();
        services.AddScoped<PayrollPrints>();
        services.AddScoped<TimeService>();
        services.AddScoped<TimePrints>();
        services.AddScoped<IEmployeeDirectory, EmployeeDirectory>();
        return services;
    }
}
