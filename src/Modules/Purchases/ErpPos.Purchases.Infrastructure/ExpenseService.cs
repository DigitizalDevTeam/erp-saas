using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using ErpPos.Purchases.Contracts;
using ErpPos.Purchases.Domain;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Contracts;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;

namespace ErpPos.Purchases.Infrastructure;

/// <summary>
/// Expenses (PHASE-03 part 5): categories (account per category in the account mapping) and direct
/// expenses paid now through Treasury or owed to a supplier. The posting hook books Dr expense /
/// Dr VAT input / Cr bank or payable; a void reverses. Expense voucher A4 (#20).
/// </summary>
public sealed class ExpenseService(ErpPosDbContext db, ITreasuryGateway treasury, IDocumentNumbering numbering, ITaxDirectory taxes, IClock clock,
    IDocumentBrandingSource branding)
{
    public const string Source = "pur_expense";
    public const string Series = "expense";

    private DateOnly Today => DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

    public async Task<IReadOnlyList<ExpenseCategoryDto>> CategoriesAsync(CancellationToken ct = default) =>
        (await db.Set<ExpenseCategory>().AsNoTracking().Where(c => !c.IsDeleted).OrderBy(c => c.Name).ToListAsync(ct).ConfigureAwait(false))
        .Select(c => new ExpenseCategoryDto(c.Id, c.Name, c.IsActive)).ToList();

    public async Task<PurchaseResult> SaveCategoryAsync(Guid? id, SaveExpenseCategoryRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Name))
        {
            return PurchaseResult.Fail("expense.category_name", "Enter the category name.");
        }

        var name = r.Name.Trim();
        if (await db.Set<ExpenseCategory>().AnyAsync(c => c.Name == name && c.Id != id && !c.IsDeleted, ct).ConfigureAwait(false))
        {
            return PurchaseResult.Fail("expense.category_exists", "Another category has this name.");
        }

        var category = id is { } existing ? await db.Set<ExpenseCategory>().FirstOrDefaultAsync(c => c.Id == existing, ct).ConfigureAwait(false) : null;
        if (category is null)
        {
            category = new ExpenseCategory(name);
            db.Add(category);
        }

        (category.Name, category.IsActive) = (name, r.IsActive);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return PurchaseResult.Ok(category.Id);
    }

    public async Task<PurchaseResult> CreateAsync(CreateExpenseRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.NetAmount <= 0 || string.IsNullOrWhiteSpace(r.Description))
        {
            return PurchaseResult.Fail("expense.invalid", "Enter what it was for and an amount above zero.");
        }

        var category = await db.Set<ExpenseCategory>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == r.CategoryId && c.IsActive && !c.IsDeleted, ct).ConfigureAwait(false);
        if (category is null)
        {
            return PurchaseResult.Fail("expense.category", "Choose an active category.");
        }

        if (r.PaidFromAccountId is null && r.VendorId is null)
        {
            return PurchaseResult.Fail("expense.who", "Choose the account it was paid from, or the supplier it is owed to.");
        }

        var vendor = r.VendorId is { } vid ? await db.Set<Vendor>().AsNoTracking().FirstOrDefaultAsync(v => v.Id == vid, ct).ConfigureAwait(false) : null;
        if (r.VendorId is not null && vendor is null)
        {
            return PurchaseResult.Fail("expense.vendor", "Supplier not found.");
        }

        var net = Math.Round(r.NetAmount, 2, MidpointRounding.AwayFromZero);
        var (rate, tax) = (0m, 0m);
        if (r.TaxCodeId is { } taxId)
        {
            var t = (await taxes.ListActiveAsync(ct).ConfigureAwait(false)).FirstOrDefault(x => x.Id == taxId);
            if (t is null)
            {
                return PurchaseResult.Fail("expense.tax", "The tax is not active.");
            }

            (rate, tax) = (t.RatePercent, Math.Round(net * t.RatePercent / 100, 2, MidpointRounding.AwayFromZero));
        }

        var number = await numbering.NextAsync(Series, r.Date, null, ct).ConfigureAwait(false);
        var expense = new Expense(number, r.Date, category.Id, r.Description.Trim(), net)
        {
            VendorId = vendor?.Id,
            Reference = string.IsNullOrWhiteSpace(r.Reference) ? null : r.Reference.Trim(),
            TaxCodeId = r.TaxCodeId,
            TaxRate = rate,
            TaxAmount = tax,
            Total = net + tax,
            PaidFromAccountId = r.PaidFromAccountId,
        };
        db.Add(expense);
        if (expense.PaidFromAccountId is { } account)
        {
            treasury.Post(new MoneyPost(Source, expense.Id, expense.Date, null, number,
                [new MoneyLine(account, false, (int)MoneyKindCode.Payment, expense.Total, null, vendor?.Name ?? expense.Description)]));
        }
        else
        {
            db.Add(new VendorEntry(vendor!.Id, expense.Date, expense.Date.AddDays(vendor.PaymentDays), Source, expense.Id, number, 0, expense.Total));
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return PurchaseResult.Ok(expense.Id, number);
    }

    public async Task<PurchaseResult> VoidAsync(Guid id, VoidPurchaseRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var expense = await db.Set<Expense>().FirstOrDefaultAsync(e => e.Id == id, ct).ConfigureAwait(false);
        if (expense is null || expense.Status == ExpenseStatus.Voided)
        {
            return PurchaseResult.Fail("expense.not_found", "Expense not found or already voided.");
        }

        if (string.IsNullOrWhiteSpace(r.Reason))
        {
            return PurchaseResult.Fail("purchase.reason", "Enter why it is voided.");
        }

        (expense.Status, expense.VoidedAtUtc, expense.VoidReason) = (ExpenseStatus.Voided, clock.UtcNow.UtcDateTime, r.Reason.Trim());
        if (expense.PaidFromAccountId is { } account)
        {
            treasury.Post(new MoneyPost(Source, expense.Id, Today, null, expense.Number,
                [new MoneyLine(account, true, (int)MoneyKindCode.Payment, expense.Total, null, expense.Description)]));
        }
        else
        {
            db.Add(new VendorEntry(expense.VendorId!.Value, Today, null, Source, expense.Id, expense.Number, expense.Total, 0));
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return PurchaseResult.Ok(expense.Id, expense.Number);
    }

    public async Task<IReadOnlyList<ExpenseDto>> ListAsync(DateOnly from, DateOnly to, Guid? categoryId, CancellationToken ct = default)
    {
        var rows = await db.Set<Expense>().AsNoTracking().Where(e => e.Date >= from && e.Date <= to && (categoryId == null || e.CategoryId == categoryId))
            .OrderByDescending(e => e.Date).ThenByDescending(e => e.CreatedAtUtc).Take(1000).ToListAsync(ct).ConfigureAwait(false);
        var categories = await db.Set<ExpenseCategory>().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct).ConfigureAwait(false);
        var vendorIds = rows.Where(e => e.VendorId != null).Select(e => e.VendorId!.Value).Distinct().ToList();
        var vendors = await db.Set<Vendor>().AsNoTracking().Where(v => vendorIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Name, ct).ConfigureAwait(false);
        return rows.Select(e => new ExpenseDto(e.Id, e.Number, e.Date, e.CategoryId, categories.GetValueOrDefault(e.CategoryId) ?? "?", e.Description, e.VendorId,
            e.VendorId is { } v ? vendors.GetValueOrDefault(v) : null, e.Reference, e.NetAmount, e.TaxAmount, e.Total, e.PaidFromAccountId, (int)e.Status)).ToList();
    }

    /// <summary>Expense voucher (#20): what, who, how much, VAT, how paid, signatures.</summary>
    public async Task<RenderedDocument?> PrintAsync(Guid id, CancellationToken ct = default)
    {
        var e = (await ListAsync(DateOnly.MinValue, DateOnly.MaxValue, null, ct).ConfigureAwait(false)).FirstOrDefault(x => x.Id == id);
        if (e is null)
        {
            return null;
        }

        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var pt = b.Language.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        string W(string en, string p) => pt ? p : en;
        string M(decimal v) => Layouts.Money(v, b.Language);
        return Layouts.A4(b, W("Expense voucher", "Comprovativo de despesa"), e.Number, e.Date, c => c.Column(col =>
        {
            col.Spacing(4);
            if (e.Status == 1)
            {
                col.Item().AlignRight().Text(W("VOIDED", "ANULADO")).FontColor(Colors.Red.Medium).Bold();
            }

            void Fact(string label, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    col.Item().Row(r =>
                    {
                        r.ConstantItem(140).Text(label).FontColor(Colors.Grey.Darken2);
                        r.RelativeItem().Text(value);
                    });
                }
            }

            Fact(W("Category", "Categoria"), e.Category);
            Fact(W("Description", "Descrição"), e.Description);
            Fact(W("Supplier", "Fornecedor"), e.Vendor);
            Fact(W("Reference", "Referência"), e.Reference);
            Fact(W("Payment", "Pagamento"), e.PaidFromAccountId is null ? W("On the supplier's account", "Na conta do fornecedor") : W("Paid", "Pago"));
            col.Item().PaddingTop(10).AlignRight().Width(240).Column(t =>
            {
                t.Item().Row(r => { r.RelativeItem().Text(W("Net", "Valor líquido")); r.AutoItem().Text(M(e.NetAmount)); });
                t.Item().Row(r => { r.RelativeItem().Text(W("VAT", "IVA")); r.AutoItem().Text(M(e.TaxAmount)); });
                t.Item().Row(r => { r.RelativeItem().Text(W("Total", "Total")).Bold(); r.AutoItem().Text($"{M(e.Total)} {b.Currency}").Bold(); });
            });
            col.Item().PaddingTop(40).Row(r =>
            {
                r.RelativeItem().Column(s => { s.Item().LineHorizontal(0.5f); s.Item().Text(W("Paid by", "Pago por")).FontSize(8); });
                r.ConstantItem(40);
                r.RelativeItem().Column(s => { s.Item().LineHorizontal(0.5f); s.Item().Text(W("Approved by", "Aprovado por")).FontSize(8); });
            });
        }));
    }
}
