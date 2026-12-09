using System.Text.Json;
using ErpPos.Platform.Data.Platform;
using ErpPos.Settings.Domain;
using Microsoft.EntityFrameworkCore;
using static ErpPos.Platform.Data.Platform.CloudImportContext;

namespace ErpPos.Settings.Infrastructure;

/// <summary>
/// ERP SaaS branches → local branches. pos_type "restaurant" opens both POS screens (restaurant and
/// retail), "retail" only the retail POS — the same screens erp-saas offers for that branch.
/// </summary>
internal sealed class BranchCloudImporter : ICloudImporter
{
    public string Entity => "branches";

    public int Order => 10;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            var name = Text(row, "name") ?? $"Branch {cloudId}";
            var restaurant = string.Equals(Text(row, "pos_type"), "restaurant", StringComparison.OrdinalIgnoreCase);
            var timeZone = TimeZoneOrLocal(Text(row, "timezone"));
            var active = Flag(row, "is_active", true);

            var localId = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false);
            var branch = localId is { } id ? await context.Db.Set<Branch>().FirstOrDefaultAsync(b => b.Id == id, ct).ConfigureAwait(false) : null;
            branch ??= await context.UnclaimedAsync(Entity, context.Db.Set<Branch>(), b => b.Name, name, ct).ConfigureAwait(false);
            if (branch is not null && localId is null)
            {
                await context.MapAsync(Entity, cloudId, branch.Id, ct).ConfigureAwait(false); // the setup branch becomes this one
            }

            if (branch is null)
            {
                var code = await FreeCodeAsync(context, $"B{cloudId}", ct).ConfigureAwait(false);
                branch = new Branch(context.CompanyId, code, name, timeZone);
                context.Db.Add(branch);
                await context.MapAsync(Entity, cloudId, branch.Id, ct).ConfigureAwait(false);
            }

            branch.Update(name, Text(row, "address"), timeZone, isRetail: true, isRestaurant: restaurant, isActive: active);
            branch.IsDeleted = false;
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct)
    {
        foreach (var branch in await context.Db.Set<Branch>().Where(b => localIds.Contains(b.Id)).ToListAsync(ct).ConfigureAwait(false))
        {
            branch.IsActive = false;
        }
    }

    private static async Task<string> FreeCodeAsync(CloudImportContext context, string wanted, CancellationToken ct)
    {
        var code = wanted.ToUpperInvariant();
        for (var i = 2; await context.Db.Set<Branch>().AnyAsync(b => b.Code == code, ct).ConfigureAwait(false); i++)
        {
            code = $"{wanted}-{i}".ToUpperInvariant();
        }

        return code;
    }

    private static string TimeZoneOrLocal(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id).Id; // IANA ids work on Windows (ICU)
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        return TimeZoneInfo.Local.Id;
    }
}

/// <summary>ERP SaaS taxes → local sales tax codes.</summary>
internal sealed class TaxCloudImporter : ICloudImporter
{
    public string Entity => "taxes";

    public int Order => 12;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            var name = Text(row, "name") ?? $"Tax {cloudId}";
            var rate = Amount(row, "rate");
            var localId = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false);
            var tax = localId is { } id ? await context.Db.Set<TaxCode>().FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false) : null;
            var code = tax?.Code ?? await FreeCodeAsync(context, $"T{cloudId}", ct).ConfigureAwait(false);
            if (tax is null)
            {
                tax = new TaxCode(code, name, rate, TaxKind.Output);
                context.Db.Add(tax);
                await context.MapAsync(Entity, cloudId, tax.Id, ct).ConfigureAwait(false);
            }

            tax.Update(code, name, rate, tax.Kind, isActive: true);
            tax.IsDeleted = false;
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct)
    {
        foreach (var tax in await context.Db.Set<TaxCode>().Where(t => localIds.Contains(t.Id)).ToListAsync(ct).ConfigureAwait(false))
        {
            tax.Update(tax.Code, tax.Name, tax.RatePercent, tax.Kind, isActive: false);
        }
    }

    private static async Task<string> FreeCodeAsync(CloudImportContext context, string wanted, CancellationToken ct)
    {
        var code = wanted;
        for (var i = 2; await context.Db.Set<TaxCode>().AnyAsync(t => t.Code == code, ct).ConfigureAwait(false); i++)
        {
            code = $"{wanted}-{i}";
        }

        return code;
    }
}

/// <summary>ERP SaaS company settings → the local company header (receipts, documents).</summary>
internal sealed class CompanySettingsCloudImporter : ICloudImporter
{
    public string Entity => "settings";

    public int Order => 5;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        var company = await context.Db.Set<Company>().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (company is null)
        {
            return;
        }

        var values = rows.Select(r => (Name: Text(r, "name"), Value: Text(r, "value"))).Where(v => v.Name is not null)
            .GroupBy(v => v.Name!).ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.Ordinal);
        string? Get(string key) => values.GetValueOrDefault(key);

        if (Get("company_name") is { } name)
        {
            company.Rename(name);
        }

        var address = string.Join(", ", new[] { Get("company_address"), Get("company_city"), Get("company_country") }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (address.Length > 0)
        {
            company.Address = address;
        }

        company.Phone = Get("company_telephone") ?? company.Phone;
        company.TaxNumber = Get("tax_number") ?? Get("vat_number") ?? Get("registration_number") ?? company.TaxNumber;
        company.DocumentFooter = Get("footer_text") ?? company.DocumentFooter;
    }

    public Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct) => Task.CompletedTask;
}
