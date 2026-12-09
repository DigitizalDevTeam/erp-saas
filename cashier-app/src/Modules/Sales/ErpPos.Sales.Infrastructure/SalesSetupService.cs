using ErpPos.Inventory.Contracts;
using ErpPos.Platform.Data;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Domain;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Infrastructure;

/// <summary>Result of a save in the Sales module.</summary>
public sealed record SalesResult(bool Success, string? ErrorCode, string? ErrorMessage, Guid? Id = null)
{
    public static SalesResult Ok(Guid? id = null) => new(true, null, null, id);

    public static SalesResult Fail(string code, string message) => new(false, code, message);
}

/// <summary>Payment methods, price levels, branch prices, tills and POS settings; seeds the defaults.</summary>
public sealed class SalesSetupService(ErpPosDbContext db, IDocumentNumbering numbering, IBranchDirectory branches, ICurrentActor actor, IStockGateway stock)
{
    /// <summary>erp-saas methods: cash, card, M-Pesa, bank transfer, credit; plus the walk-in customer.</summary>
    public async Task EnsureDefaultsAsync(CancellationToken ct = default)
    {
        if (!await db.Set<PaymentMethod>().AnyAsync(ct).ConfigureAwait(false))
        {
            db.AddRange(
                new PaymentMethod("CASH", "Numerário", PaymentKind.Cash) { Sort = 1 },
                new PaymentMethod("CARD", "Cartão (POS)", PaymentKind.Card) { Sort = 2, NeedsReference = true },
                new PaymentMethod("MPESA", "M-Pesa", PaymentKind.MobileMoney) { Sort = 3, NeedsReference = true },
                new PaymentMethod("EMOLA", "e-Mola", PaymentKind.MobileMoney) { Sort = 4, NeedsReference = true },
                new PaymentMethod("TRANSF", "Transferência bancária", PaymentKind.BankTransfer) { Sort = 5, NeedsReference = true },
                new PaymentMethod("CREDIT", "Crédito (conta do cliente)", PaymentKind.Credit) { Sort = 6 });
        }

        var settings = await SettingsAsync(ct).ConfigureAwait(false);
        if (settings.WalkInCustomerId is null)
        {
            var walkIn = await db.Set<Customer>().FirstOrDefaultAsync(c => c.IsWalkIn, ct).ConfigureAwait(false);
            if (walkIn is null)
            {
                walkIn = new Customer(await numbering.NextAsync("customer", DateOnly.FromDateTime(DateTime.UtcNow), null, ct).ConfigureAwait(false), "Consumidor final")
                    { IsWalkIn = true, CreditDays = 0 };
                db.Add(walkIn);
            }

            settings.WalkInCustomerId = walkIn.Id;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<PosSettings> SettingsAsync(CancellationToken ct = default)
    {
        var s = await db.Set<PosSettings>().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (s is null)
        {
            s = new PosSettings();
            db.Add(s);
        }

        return s;
    }

    public async Task<SalesResult> SaveSettingsAsync(PosSettingsDto r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.MaxDiscountPercent is < 0 or > 100)
        {
            return SalesResult.Fail("settings.discount", "The discount limit must be between 0 and 100 %.");
        }

        var s = await SettingsAsync(ct).ConfigureAwait(false);
        s.MaxDiscountPercent = r.MaxDiscountPercent;
        if (r.WalkInCustomerId is { } id)
        {
            s.WalkInCustomerId = id;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SalesResult.Ok(s.Id);
    }

    // ---- payment methods ----------------------------------------------------------------------

    public async Task<IReadOnlyList<PaymentMethodDto>> PaymentMethodsAsync(bool includeInactive, CancellationToken ct = default)
    {
        await EnsureDefaultsAsync(ct).ConfigureAwait(false);
        return await db.Set<PaymentMethod>().AsNoTracking().Where(m => includeInactive || m.IsActive).OrderBy(m => m.Sort).ThenBy(m => m.Name)
            .Select(m => new PaymentMethodDto(m.Id, m.Code, m.Name, (int)m.Kind, m.NeedsReference, m.Sort, m.IsActive, m.AccountId)).ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<SalesResult> SavePaymentMethodAsync(Guid? id, SavePaymentMethodRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Code) || string.IsNullOrWhiteSpace(r.Name) || !Enum.IsDefined(typeof(PaymentKind), r.Kind))
        {
            return SalesResult.Fail("payment_method.invalid", "Enter a code, a name and the kind of payment.");
        }

        var code = r.Code.Trim().ToUpperInvariant();
        if (await db.Set<PaymentMethod>().AnyAsync(m => m.Code == code && m.Id != id, ct).ConfigureAwait(false))
        {
            return SalesResult.Fail("payment_method.code_taken", "Another payment method has this code.");
        }

        var m = id is { } existing ? await db.Set<PaymentMethod>().FirstOrDefaultAsync(x => x.Id == existing, ct).ConfigureAwait(false) : null;
        if (id is not null && m is null)
        {
            return SalesResult.Fail("payment_method.not_found", "Payment method not found.");
        }

        if (m is null)
        {
            m = new PaymentMethod(code, r.Name, (PaymentKind)r.Kind);
            db.Add(m);
        }

        (m.Code, m.Name, m.Kind, m.NeedsReference, m.Sort, m.IsActive, m.AccountId) = (code, r.Name.Trim(), (PaymentKind)r.Kind, r.NeedsReference, r.Sort, r.IsActive, r.AccountId);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SalesResult.Ok(m.Id);
    }

    // ---- price levels ---------------------------------------------------------------------------

    public async Task<IReadOnlyList<PriceLevelDto>> PriceLevelsAsync(CancellationToken ct = default) =>
        await db.Set<PriceLevel>().AsNoTracking().OrderBy(l => l.Name)
            .Select(l => new PriceLevelDto(l.Id, l.Name, (int)l.Kind, l.Value, l.IsActive)).ToListAsync(ct).ConfigureAwait(false);

    public async Task<SalesResult> SavePriceLevelAsync(Guid? id, SavePriceLevelRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Name) || r.Value < 0 || (r.Kind == 0 && r.Value > 100) || !Enum.IsDefined(typeof(PriceLevelKind), r.Kind))
        {
            return SalesResult.Fail("price_level.invalid", "Enter a name and a discount (percent 0–100, or an amount ≥ 0).");
        }

        var l = id is { } existing ? await db.Set<PriceLevel>().FirstOrDefaultAsync(x => x.Id == existing, ct).ConfigureAwait(false) : null;
        if (id is not null && l is null)
        {
            return SalesResult.Fail("price_level.not_found", "Price level not found.");
        }

        if (l is null)
        {
            l = new PriceLevel(r.Name, (PriceLevelKind)r.Kind, r.Value);
            db.Add(l);
        }

        (l.Name, l.Kind, l.Value, l.IsActive) = (r.Name.Trim(), (PriceLevelKind)r.Kind, r.Value, r.IsActive);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SalesResult.Ok(l.Id);
    }

    // ---- branch prices --------------------------------------------------------------------------

    public async Task<IReadOnlyList<BranchPriceDto>> BranchPricesAsync(Guid productId, CancellationToken ct = default) =>
        (await db.Set<BranchPrice>().AsNoTracking().Where(p => p.ProductId == productId && !p.IsDeleted).ToListAsync(ct).ConfigureAwait(false))
        .Select(p => new BranchPriceDto(p.BranchId, p.VariantId == Guid.Empty ? null : p.VariantId, p.Price)).ToList();

    public async Task<SalesResult> SaveBranchPricesAsync(Guid productId, SaveBranchPricesRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Prices.Any(p => p.Price < 0) || r.Prices.GroupBy(p => (p.BranchId, p.VariantId)).Any(g => g.Count() > 1))
        {
            return SalesResult.Fail("branch_price.invalid", "One price per branch (and variant), not negative.");
        }

        var old = await db.Set<BranchPrice>().Where(p => p.ProductId == productId).ToListAsync(ct).ConfigureAwait(false);
        db.RemoveRange(old);
        foreach (var p in r.Prices)
        {
            db.Add(new BranchPrice(p.BranchId, productId, p.VariantId ?? Guid.Empty, p.Price));
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SalesResult.Ok(productId);
    }

    // ---- tills ----------------------------------------------------------------------------------

    public async Task<IReadOnlyList<TillDto>> TillsAsync(CancellationToken ct = default) =>
        await db.Set<Till>().AsNoTracking().OrderBy(t => t.Code)
            .Select(t => new TillDto(t.Id, t.PairedDeviceId, t.BranchId, t.Code, t.Name, t.WarehouseId, t.IsActive)).ToListAsync(ct).ConfigureAwait(false);

    /// <summary>
    /// This PC's till; a PC selling for the first time becomes the next till ("Caixa 3") in the first
    /// branch, so the series starts at once. Branch and warehouse are changed in POS setup.
    /// </summary>
    public async Task<Till?> TillForDeviceAsync(Guid? deviceId, bool register, CancellationToken ct = default)
    {
        if (deviceId is not { } device)
        {
            return null;
        }

        var till = await db.Set<Till>().FirstOrDefaultAsync(t => t.PairedDeviceId == device, ct).ConfigureAwait(false);
        if (till is not null)
        {
            // A till made before its branch had a selling warehouse: give it the branch's default now.
            if (till.WarehouseId is null && register
                && (await branches.ListActiveAsync(ct).ConfigureAwait(false)).FirstOrDefault(b => b.Id == till.BranchId) is { } own)
            {
                till.WarehouseId = await stock.EnsureSellingWarehouseAsync(own.Id, own.Code, own.Name, ct).ConfigureAwait(false);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            return till;
        }

        if (!register)
        {
            return null;
        }

        // A new till goes to the main branch (lowest code) and sells from its first selling warehouse
        // (created when the branch has none yet); both can be changed in POS setup.
        var active = await branches.ListActiveAsync(ct).ConfigureAwait(false);
        var branch = active.OrderBy(b => b.Code, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        if (branch is null)
        {
            return null;
        }

        var codes = await db.Set<Till>().Select(t => t.Code).ToListAsync(ct).ConfigureAwait(false);
        var next = codes.Select(c => int.TryParse(c, out var n) ? n : 0).DefaultIfEmpty(0).Max() + 1;
        till = new Till(device, branch.Id, next.ToString(System.Globalization.CultureInfo.InvariantCulture), $"Caixa {next}")
        {
            WarehouseId = await stock.EnsureSellingWarehouseAsync(branch.Id, branch.Code, branch.Name, ct).ConfigureAwait(false),
        };
        db.Add(till);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return till;
    }

    public Task<Till?> CurrentTillAsync(CancellationToken ct = default) => TillForDeviceAsync(actor.DeviceId, register: true, ct);

    public async Task<SalesResult> SaveTillAsync(Guid id, SaveTillRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var till = await db.Set<Till>().FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
        if (till is null)
        {
            return SalesResult.Fail("till.not_found", "Till not found.");
        }

        if (string.IsNullOrWhiteSpace(r.Name) || !(await branches.ListActiveAsync(ct).ConfigureAwait(false)).Any(b => b.Id == r.BranchId))
        {
            return SalesResult.Fail("till.invalid", "Enter a name and an active branch.");
        }

        // The till sells from a warehouse of its own branch (other warehouses only line by line, through the picker).
        if (r.WarehouseId is { } w && !(await stock.SellingWarehousesAsync(r.BranchId, ct).ConfigureAwait(false)).Contains(w))
        {
            return SalesResult.Fail("till.warehouse", "The warehouse must belong to the till's branch and allow sales.");
        }

        (till.BranchId, till.Name, till.WarehouseId, till.IsActive) = (r.BranchId, r.Name.Trim(), r.WarehouseId, r.IsActive);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SalesResult.Ok(till.Id);
    }
}
