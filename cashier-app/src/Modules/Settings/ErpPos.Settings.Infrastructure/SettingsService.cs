using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.Settings.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Settings.Infrastructure;

/// <summary>Settings screens: company & branding, branches, taxes, numbering templates.</summary>
public sealed class SettingsService(ErpPosDbContext db, FileStore files)
{
    private const int MaxLogoBytes = 1024 * 1024;

    // ---- Company & branding -------------------------------------------------------------

    public async Task<CompanyDto?> GetCompanyAsync(CancellationToken ct = default)
    {
        var c = await db.Set<Company>().AsNoTracking().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return c is null ? null : new CompanyDto(
            c.Name, c.TaxNumber, c.Address, c.Phone, c.Email, c.Website, c.BaseCurrency, c.DocumentLanguage,
            c.DocumentFooter, c.AccentColor, c.LogoFile is not null && files.Exists(c.LogoFile));
    }

    public async Task<SettingsResult> SaveCompanyAsync(CompanyDto dto, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        if (string.IsNullOrWhiteSpace(dto.Name))
        {
            return SettingsResult.Fail("company.name", "Enter the company name.");
        }

        if (!IsHexColor(dto.AccentColor))
        {
            return SettingsResult.Fail("company.color", "The accent colour must look like #1F4E79.");
        }

        var c = await db.Set<Company>().FirstAsync(ct).ConfigureAwait(false);
        c.Rename(dto.Name);
        c.TaxNumber = Clean(dto.TaxNumber);
        c.Address = Clean(dto.Address);
        c.Phone = Clean(dto.Phone);
        c.Email = Clean(dto.Email);
        c.Website = Clean(dto.Website);
        c.DocumentLanguage = dto.DocumentLanguage is "en" ? "en" : "pt";
        c.DocumentFooter = Clean(dto.DocumentFooter);
        c.AccentColor = dto.AccentColor.Trim().ToUpperInvariant();
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SettingsResult.Ok(c.Id);
    }

    public async Task<SettingsResult> SaveLogoAsync(LogoUpload upload, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(upload);
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(upload.Base64);
        }
        catch (FormatException)
        {
            return SettingsResult.Fail("logo.invalid", "The file could not be read.");
        }

        var extension = ImageExtension(bytes);
        if (extension is null)
        {
            return SettingsResult.Fail("logo.type", "Use a PNG or JPEG image.");
        }

        if (bytes.Length > MaxLogoBytes)
        {
            return SettingsResult.Fail("logo.size", "The logo must be smaller than 1 MB.");
        }

        var c = await db.Set<Company>().FirstAsync(ct).ConfigureAwait(false);
        var name = "company-logo" + extension;
        await files.WriteAsync(name, bytes, ct).ConfigureAwait(false);
        c.LogoFile = name;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SettingsResult.Ok(c.Id);
    }

    public async Task<(byte[] Bytes, string ContentType)?> GetLogoAsync(CancellationToken ct = default)
    {
        var c = await db.Set<Company>().AsNoTracking().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (c?.LogoFile is null || !files.Exists(c.LogoFile))
        {
            return null;
        }

        var bytes = await files.ReadAsync(c.LogoFile, ct).ConfigureAwait(false);
        return (bytes, c.LogoFile.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg");
    }

    // ---- Branches ------------------------------------------------------------------------

    public async Task<IReadOnlyList<BranchDto>> ListBranchesAsync(CancellationToken ct = default) =>
        await db.Set<Branch>().AsNoTracking().OrderBy(b => b.Code)
            .Select(b => new BranchDto(b.Id, b.Code, b.Name, b.Address, b.TimeZoneId, b.IsRetail, b.IsRestaurant, b.IsActive))
            .ToListAsync(ct).ConfigureAwait(false);

    public async Task<SettingsResult> SaveBranchAsync(Guid? id, SaveBranchRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Code))
        {
            return SettingsResult.Fail("branch.required", "Enter the code and name.");
        }

        if (!request.IsRetail && !request.IsRestaurant)
        {
            return SettingsResult.Fail("branch.kind", "A branch is a shop, a restaurant, or both.");
        }

        var code = request.Code.Trim().ToUpperInvariant();
        if (await db.Set<Branch>().AnyAsync(b => b.Code == code && b.Id != id, ct).ConfigureAwait(false))
        {
            return SettingsResult.Fail("branch.code_taken", "Another branch already uses this code.");
        }

        Branch branch;
        if (id is null)
        {
            var company = await db.Set<Company>().FirstAsync(ct).ConfigureAwait(false);
            branch = new Branch(company.Id, code, request.Name, request.TimeZoneId);
            db.Add(branch);
        }
        else
        {
            branch = await db.Set<Branch>().FirstAsync(b => b.Id == id, ct).ConfigureAwait(false);
            if (!request.IsActive && branch.IsActive
                && await db.Set<Branch>().CountAsync(b => b.IsActive, ct).ConfigureAwait(false) <= 1)
            {
                return SettingsResult.Fail("branch.last", "At least one branch must stay active.");
            }
        }

        branch.Update(request.Name, request.Address, request.TimeZoneId, request.IsRetail, request.IsRestaurant, request.IsActive);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SettingsResult.Ok(branch.Id);
    }

    // ---- Taxes ---------------------------------------------------------------------------

    public async Task<IReadOnlyList<TaxDto>> ListTaxesAsync(CancellationToken ct = default) =>
        await db.Set<TaxCode>().AsNoTracking().OrderBy(t => t.Code)
            .Select(t => new TaxDto(t.Id, t.Code, t.Name, t.RatePercent, (int)t.Kind, t.IsActive))
            .ToListAsync(ct).ConfigureAwait(false);

    public async Task<SettingsResult> SaveTaxAsync(Guid? id, SaveTaxRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name))
        {
            return SettingsResult.Fail("tax.required", "Enter the code and name.");
        }

        if (request.RatePercent is < 0 or > 100)
        {
            return SettingsResult.Fail("tax.rate", "The rate must be between 0 and 100 %.");
        }

        var code = request.Code.Trim().ToUpperInvariant();
        if (await db.Set<TaxCode>().AnyAsync(t => t.Code == code && t.Id != id, ct).ConfigureAwait(false))
        {
            return SettingsResult.Fail("tax.code_taken", "Another tax already uses this code.");
        }

        var kind = Enum.IsDefined(typeof(TaxKind), request.Kind) ? (TaxKind)request.Kind : TaxKind.Both;
        TaxCode tax;
        if (id is null)
        {
            tax = new TaxCode(code, request.Name, request.RatePercent, kind);
            db.Add(tax);
        }
        else
        {
            tax = await db.Set<TaxCode>().FirstAsync(t => t.Id == id, ct).ConfigureAwait(false);
        }

        tax.Update(code, request.Name, request.RatePercent, kind, request.IsActive);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SettingsResult.Ok(tax.Id);
    }

    // ---- Numbering templates -------------------------------------------------------------

    public async Task<IReadOnlyList<NumberingDto>> ListNumberingAsync(CancellationToken ct = default)
    {
        var templates = await db.Set<DocumentSeries>().AsNoTracking().Where(s => s.FiscalYear == null && s.TillId == null)
            .ToListAsync(ct).ConfigureAwait(false);
        var year = DateTime.Today.Year;
        var running = await db.Set<DocumentSeries>().AsNoTracking().Where(s => s.FiscalYear == year && s.TillId == null)
            .ToListAsync(ct).ConfigureAwait(false);

        return DocumentTypes.Defaults
            .Select(d =>
            {
                var t = templates.FirstOrDefault(x => x.DocumentType == d.Type);
                var r = running.FirstOrDefault(x => x.DocumentType == d.Type);
                var prefix = t?.Prefix ?? d.Prefix;
                var padding = t?.Padding ?? 5;
                var example = new DocumentSeries(d.Type, prefix, padding, year, null).Format(r?.NextNumber ?? 1);
                return new NumberingDto(d.Type, d.Module, prefix, padding, example);
            })
            .ToList();
    }

    /// <summary>Changes the prefix/padding. Applies to the template and to the running series of this year.</summary>
    public async Task<SettingsResult> SaveNumberingAsync(SaveNumberingRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (DocumentTypes.Defaults.All(d => d.Type != request.DocumentType))
        {
            return SettingsResult.Fail("numbering.type", "Unknown document type.");
        }

        if (request.Padding is < 1 or > 10 || (request.Prefix ?? string.Empty).Trim().Length > 20)
        {
            return SettingsResult.Fail("numbering.format", "Prefix up to 20 characters; 1 to 10 digits.");
        }

        var rows = await db.Set<DocumentSeries>().Where(s => s.DocumentType == request.DocumentType && s.TillId == null
                && (s.FiscalYear == null || s.FiscalYear == DateTime.Today.Year))
            .ToListAsync(ct).ConfigureAwait(false);
        if (rows.All(r => r.FiscalYear is not null))
        {
            var template = new DocumentSeries(request.DocumentType, request.Prefix ?? string.Empty, request.Padding, null, null);
            db.Add(template);
        }

        foreach (var row in rows)
        {
            row.SetFormat(request.Prefix ?? string.Empty, request.Padding);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SettingsResult.Ok();
    }

    /// <summary>Creates missing template rows with default prefixes and the common Mozambique VAT rates (setup / start).</summary>
    public async Task EnsureDefaultsAsync(CancellationToken ct = default)
    {
        var company = await db.Set<Company>().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (company is null)
        {
            return;
        }

        // Companies created before branding existed have an empty colour: give them the default.
        if (!IsHexColor(company.AccentColor))
        {
            company.AccentColor = "#1F4E79";
        }

        var existing = await db.Set<DocumentSeries>().Where(s => s.FiscalYear == null && s.TillId == null)
            .Select(s => s.DocumentType).ToListAsync(ct).ConfigureAwait(false);
        foreach (var d in DocumentTypes.Defaults.Where(d => !existing.Contains(d.Type)))
        {
            db.Add(new DocumentSeries(d.Type, d.Prefix, 5, null, null));
        }

        if (!await db.Set<TaxCode>().AnyAsync(ct).ConfigureAwait(false))
        {
            db.Add(new TaxCode("IVA16", "IVA 16%", 16m, TaxKind.Both));
            db.Add(new TaxCode("ISENTO", "Isento de IVA", 0m, TaxKind.Both));
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsHexColor(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value[1..].All(Uri.IsHexDigit);

    private static string? ImageExtension(byte[] bytes) => bytes switch
    {
        [0x89, 0x50, 0x4E, 0x47, ..] => ".png",
        [0xFF, 0xD8, 0xFF, ..] => ".jpg",
        _ => null,
    };
}
