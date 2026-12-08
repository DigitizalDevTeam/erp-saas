using System.Text.Json;
using ErpPos.Platform.Data.Platform;
using ErpPos.Sales.Domain;
using Microsoft.EntityFrameworkCore;
using static ErpPos.Platform.Data.Platform.CloudImportContext;

namespace ErpPos.Sales.Infrastructure;

/// <summary>ERP SaaS pos_areas → dining areas; the area's floor layout places its tables.</summary>
internal sealed class DiningAreaCloudImporter : ICloudImporter
{
    /// <summary>ERP SaaS floor designer: pixels; the local floor: 40-pixel cells.</summary>
    private const double Cell = 40;

    public string Entity => "pos_areas";

    public int Order => 40;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            if (await context.LocalIdAsync("branches", Number(row, "branch_id"), ct).ConfigureAwait(false) is not { } branchId)
            {
                continue;
            }

            var area = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false) is { } id
                ? await context.Db.Set<DiningArea>().FirstOrDefaultAsync(a => a.Id == id, ct).ConfigureAwait(false)
                : null;
            if (area is null)
            {
                area = new DiningArea(branchId, Text(row, "name") ?? $"Area {cloudId}");
                context.Db.Add(area);
                await context.MapAsync(Entity, cloudId, area.Id, ct).ConfigureAwait(false);
            }

            area.BranchId = branchId;
            area.Name = Text(row, "name") ?? area.Name;
            area.Sort = (int)(Number(row, "sort_order") ?? 0);
            area.IsActive = true;
            area.IsDeleted = false;

            var positions = Layout(row);
            if (positions.Count > 0)
            {
                context.Items["layout:" + area.Id] = positions;
                await PlaceAsync(context, positions, ct).ConfigureAwait(false);
            }
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct)
    {
        foreach (var a in await context.Db.Set<DiningArea>().Where(a => localIds.Contains(a.Id)).ToListAsync(ct).ConfigureAwait(false))
        {
            a.IsActive = false;
        }
    }

    /// <summary>Table positions from the ERP SaaS layout JSON (version 1: elements with table_id, x, y, w, h).</summary>
    internal static Dictionary<long, (int X, int Y, int W, int H, int Shape)> Layout(JsonElement row)
    {
        var result = new Dictionary<long, (int, int, int, int, int)>();
        if (!row.TryGetProperty("layout", out var raw))
        {
            return result;
        }

        JsonElement layout;
        try
        {
            layout = raw.ValueKind == JsonValueKind.String ? JsonDocument.Parse(raw.GetString()!).RootElement : raw;
        }
        catch (JsonException)
        {
            return result;
        }

        if (layout.ValueKind != JsonValueKind.Object || !layout.TryGetProperty("elements", out var elements) || elements.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var el in elements.EnumerateArray())
        {
            if (Number(el, "table_id") is not { } tableId)
            {
                continue;
            }

            var round = Text(el, "type")?.StartsWith("table-round", StringComparison.Ordinal) == true;
            result[tableId] = ((int)Math.Round((double)Amount(el, "x") / Cell), (int)Math.Round((double)Amount(el, "y") / Cell),
                Math.Max(1, (int)Math.Round((double)Amount(el, "w", 80) / Cell)), Math.Max(1, (int)Math.Round((double)Amount(el, "h", 80) / Cell)), round ? 1 : 0);
        }

        return result;
    }

    internal static async Task PlaceAsync(CloudImportContext context, Dictionary<long, (int X, int Y, int W, int H, int Shape)> positions, CancellationToken ct)
    {
        foreach (var (cloudTableId, p) in positions)
        {
            if (await context.LocalIdAsync("pos_tables", cloudTableId, ct).ConfigureAwait(false) is not { } tableId)
            {
                continue;
            }

            var table = await context.Db.Set<DiningTable>().FirstOrDefaultAsync(t => t.Id == tableId, ct).ConfigureAwait(false);
            if (table is not null)
            {
                (table.PosX, table.PosY, table.Width, table.Height, table.Shape) = (p.X, p.Y, p.W, p.H, p.Shape);
            }
        }
    }
}

internal sealed class DiningTableCloudImporter : ICloudImporter
{
    public string Entity => "pos_tables";

    public int Order => 41;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            var areaId = await context.LocalIdAsync("pos_areas", Number(row, "area_id"), ct).ConfigureAwait(false);
            var branchId = await context.LocalIdAsync("branches", Number(row, "branch_id"), ct).ConfigureAwait(false);
            if (areaId is null || branchId is null)
            {
                continue;
            }

            var name = Text(row, "name") ?? $"Table {cloudId}";
            var seats = (int)Math.Max(1, Number(row, "capacity") ?? 4);
            var table = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false) is { } id
                ? await context.Db.Set<DiningTable>().FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false)
                : null;
            if (table is null)
            {
                table = new DiningTable(areaId.Value, branchId.Value, name, seats);
                context.Db.Add(table);
                await context.MapAsync(Entity, cloudId, table.Id, ct).ConfigureAwait(false);
            }

            (table.AreaId, table.BranchId, table.Name, table.Seats) = (areaId.Value, branchId.Value, name, seats);
            table.IsActive = true;
            table.IsDeleted = false;

            if (context.Items.TryGetValue("layout:" + areaId.Value, out var positions)
                && positions is Dictionary<long, (int X, int Y, int W, int H, int Shape)> map && map.TryGetValue(cloudId, out var p))
            {
                (table.PosX, table.PosY, table.Width, table.Height, table.Shape) = (p.X, p.Y, p.W, p.H, p.Shape);
            }
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct)
    {
        foreach (var t in await context.Db.Set<DiningTable>().Where(t => localIds.Contains(t.Id)).ToListAsync(ct).ConfigureAwait(false))
        {
            t.IsActive = false;
        }
    }
}

/// <summary>ERP SaaS customers → local customers (the walk-in customer becomes the local walk-in).</summary>
internal sealed class CustomerCloudImporter : ICloudImporter
{
    public string Entity => "customers";

    public int Order => 45;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            var name = Text(row, "name") ?? $"Customer {cloudId}";
            var walkIn = Flag(row, "is_walk_in");
            var customer = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false) is { } id
                ? await context.Db.Set<Customer>().FirstOrDefaultAsync(c => c.Id == id, ct).ConfigureAwait(false)
                : null;
            if (customer is null && walkIn)
            {
                var walkInId = await context.Db.Set<PosSettings>().Select(s => s.WalkInCustomerId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                customer = walkInId is { } w ? await context.Db.Set<Customer>().FirstOrDefaultAsync(c => c.Id == w, ct).ConfigureAwait(false) : null;
            }

            if (customer is null)
            {
                var code = Text(row, "customer_id") is { } number ? $"C{number}" : $"C{cloudId}";
                for (var i = 2; await context.Db.Set<Customer>().AnyAsync(c => c.Code == code, ct).ConfigureAwait(false); i++)
                {
                    code = $"C{cloudId}-{i}";
                }

                customer = new Customer(code, name);
                context.Db.Add(customer);
            }

            await context.MapAsync(Entity, cloudId, customer.Id, ct).ConfigureAwait(false);
            customer.Name = name;
            customer.TaxNumber = Text(row, "tax_number");
            customer.Phone = Text(row, "contact") ?? Text(row, "billing_phone");
            customer.Email = Text(row, "email");
            customer.Address = Text(row, "billing_address");
            customer.CreditLimit = Amount(row, "credit_limit");
            customer.CreditDays = Days(Text(row, "credit_terms")) ?? customer.CreditDays;
            var level = Text(row, "price_level_id")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            customer.PriceLevelId = long.TryParse(level, System.Globalization.CultureInfo.InvariantCulture, out var levelId)
                ? await context.LocalIdAsync("price_levels", levelId, ct).ConfigureAwait(false)
                : null;
            customer.IsWalkIn = customer.IsWalkIn || walkIn;
            customer.IsActive = Flag(row, "is_active", true);
            customer.IsDeleted = false;
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct)
    {
        foreach (var c in await context.Db.Set<Customer>().Where(c => localIds.Contains(c.Id) && !c.IsWalkIn).ToListAsync(ct).ConfigureAwait(false))
        {
            c.IsActive = false;
        }
    }

    /// <summary>"30 days" → 30.</summary>
    private static int? Days(string? terms)
    {
        var digits = new string((terms ?? string.Empty).TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}

/// <summary>ERP SaaS price levels (fixed amount or percentage off) → customer price levels.</summary>
internal sealed class PriceLevelCloudImporter : ICloudImporter
{
    public string Entity => "price_levels";

    public int Order => 43;

    public async Task ImportAsync(IReadOnlyList<JsonElement> rows, CloudImportContext context, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var cloudId = Number(row, "id")!.Value;
            var name = Text(row, "name") ?? $"Level {cloudId}";
            var kind = Text(row, "type") == "percentage" ? PriceLevelKind.Percent : PriceLevelKind.Amount;
            var level = await context.LocalIdAsync(Entity, cloudId, ct).ConfigureAwait(false) is { } id
                ? await context.Db.Set<PriceLevel>().FirstOrDefaultAsync(l => l.Id == id, ct).ConfigureAwait(false)
                : null;
            if (level is null)
            {
                level = new PriceLevel(name, kind, 0);
                context.Db.Add(level);
                await context.MapAsync(Entity, cloudId, level.Id, ct).ConfigureAwait(false);
            }

            (level.Name, level.Kind, level.Value, level.IsActive) = (name, kind, Amount(row, "value"), true);
        }
    }

    public async Task RemoveAsync(IReadOnlyList<Guid> localIds, CloudImportContext context, CancellationToken ct)
    {
        foreach (var l in await context.Db.Set<PriceLevel>().Where(l => localIds.Contains(l.Id)).ToListAsync(ct).ConfigureAwait(false))
        {
            l.IsActive = false;
        }
    }
}
