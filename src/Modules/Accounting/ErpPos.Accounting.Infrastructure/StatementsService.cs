using ErpPos.Accounting.Contracts;
using ErpPos.Accounting.Domain;
using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using ErpPos.Purchases.Domain;
using ErpPos.Sales.Domain;
using ErpPos.Treasury.Domain;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;

namespace ErpPos.Accounting.Infrastructure;

/// <summary>
/// Financial statements from the one ledger (PHASE-04 part 2): balance sheet, P&amp;L, cash flow,
/// receivables / payables ageing, trial balance — grouped by the account tree (second-level
/// accounts), never by account names (fixes A13). One report shape, one A4 print for all.
/// </summary>
public sealed class StatementsService(ErpPosDbContext db, AccountingService accounting, IDocumentBrandingSource branding)
{
    private sealed record Row(Guid Id, string Code, string Name, AccountClass Class, Guid? ParentId, decimal Balance);

    private static string W(string en, string pt, string lang) => lang.StartsWith("pt", StringComparison.OrdinalIgnoreCase) ? pt : en;

    public async Task<ReportDto> BuildAsync(string kind, DateOnly from, DateOnly to, Guid? branchId, bool compare, string lang, CancellationToken ct = default) => kind switch
    {
        "balance_sheet" => await BalanceSheetAsync(to, branchId, lang, ct).ConfigureAwait(false),
        "pnl" => await ProfitAndLossAsync(from, to, branchId, compare, lang, ct).ConfigureAwait(false),
        "cash_flow" => await CashFlowAsync(from, to, lang, ct).ConfigureAwait(false),
        "ageing_ar" => await AgeingAsync(receivable: true, to, lang, ct).ConfigureAwait(false),
        "ageing_ap" => await AgeingAsync(receivable: false, to, lang, ct).ConfigureAwait(false),
        _ => await TrialAsync(from, to, branchId, lang, ct).ConfigureAwait(false),
    };

    /// <summary>Balances per account over a date range (debit − credit), with account names in the PC's language.</summary>
    private async Task<List<Row>> BalancesAsync(DateOnly? from, DateOnly to, Guid? branchId, string lang, CancellationToken ct)
    {
        var sums = await db.Set<JournalLine>().AsNoTracking()
            .Where(l => l.Date <= to && (from == null || l.Date >= from) && (branchId == null || l.BranchId == branchId))
            .GroupBy(l => l.AccountId).Select(g => new { g.Key, B = g.Sum(l => l.Debit - l.Credit) }).ToDictionaryAsync(x => x.Key, x => x.B, ct).ConfigureAwait(false);
        var accounts = await accounting.AccountsAsync(lang, ct).ConfigureAwait(false);
        return accounts.Select(a => new Row(a.Id, a.Code, a.Name, (AccountClass)a.Class, a.ParentId, sums.GetValueOrDefault(a.Id))).ToList();
    }

    /// <summary>The second-level account above this one (e.g. 11 Caixa for 112), used as the group.</summary>
    private static Row Group(Row a, Dictionary<Guid, Row> byId)
    {
        var current = a;
        var chain = new List<Row> { a };
        while (current.ParentId is { } p && byId.TryGetValue(p, out var parent))
        {
            chain.Add(parent);
            current = parent;
        }

        return chain.Count >= 2 ? chain[^2] : a;
    }

    private static IEnumerable<ReportRowDto> Section(string title, IEnumerable<Row> rows, Dictionary<Guid, Row> byId, Func<Row, decimal> value, string totalLabel,
        Func<Row, decimal>? compare = null)
    {
        var list = rows.Where(r => value(r) != 0 || (compare is not null && compare(r) != 0)).ToList();
        yield return new ReportRowDto(title, [], 0, false);
        foreach (var g in list.GroupBy(r => Group(r, byId)).OrderBy(g => g.Key.Code, StringComparer.Ordinal))
        {
            yield return new ReportRowDto(g.Key.Name, Values(g.Sum(value), compare is null ? null : g.Sum(compare)), 1, false, g.Key.Code);
            foreach (var a in g.OrderBy(a => a.Code, StringComparer.Ordinal).Where(a => a.Id != g.Key.Id))
            {
                yield return new ReportRowDto(a.Name, Values(value(a), compare?.Invoke(a)), 2, false, a.Code);
            }
        }

        yield return new ReportRowDto(totalLabel, Values(list.Sum(value), compare is null ? null : list.Sum(compare)), 0, true);
    }

    private static IReadOnlyList<decimal?> Values(decimal v, decimal? c) => c is null ? [v] : [v, c];

    // ---- balance sheet -----------------------------------------------------------------------

    public async Task<ReportDto> BalanceSheetAsync(DateOnly asOf, Guid? branchId, string lang, CancellationToken ct = default)
    {
        var rows = await BalancesAsync(null, asOf, branchId, lang, ct).ConfigureAwait(false);
        var byId = rows.ToDictionary(r => r.Id);
        var postable = rows.Where(r => !rows.Any(c => c.ParentId == r.Id)).ToList();

        // The result not yet closed: income and expense to date (closed years are at zero after closing).
        var result = -postable.Where(r => r.Class is AccountClass.Income or AccountClass.Expense).Sum(r => r.Balance);
        var assets = postable.Where(r => r.Class == AccountClass.Asset).ToList();
        var claims = postable.Where(r => r.Class is AccountClass.Liability or AccountClass.Equity).ToList();
        var list = new List<ReportRowDto>();
        list.AddRange(Section(W("Assets", "Activo", lang), assets, byId, r => r.Balance, W("Total assets", "Total do activo", lang)));
        list.AddRange(Section(W("Equity and liabilities", "Capital próprio e passivo", lang), claims, byId, r => -r.Balance, W("Subtotal", "Subtotal", lang)));
        list.Add(new ReportRowDto(W("Result of the period (not yet closed)", "Resultado do período (por fechar)", lang), [result], 1, false));
        list.Add(new ReportRowDto(W("Total equity and liabilities", "Total do capital próprio e passivo", lang), [-claims.Sum(r => r.Balance) + result], 0, true));
        return new ReportDto("balance_sheet", W("Balance sheet", "Balanço", lang), $"{W("At", "Em", lang)} {asOf:dd/MM/yyyy}", [W("Amount", "Valor", lang)], list);
    }

    // ---- P&L ---------------------------------------------------------------------------------

    public async Task<ReportDto> ProfitAndLossAsync(DateOnly from, DateOnly to, Guid? branchId, bool compare, string lang, CancellationToken ct = default)
    {
        var rows = await BalancesAsync(from, to, branchId, lang, ct).ConfigureAwait(false);
        var days = to.DayNumber - from.DayNumber;
        var prevTo = from.AddDays(-1);
        var prev = compare ? (await BalancesAsync(prevTo.AddDays(-days), prevTo, branchId, lang, ct).ConfigureAwait(false)).ToDictionary(r => r.Id, r => r.Balance) : null;
        var byId = rows.ToDictionary(r => r.Id);
        var postable = rows.Where(r => !rows.Any(c => c.ParentId == r.Id)).ToList();
        Func<Row, decimal>? prevIncome = prev is null ? null : r => -prev.GetValueOrDefault(r.Id);
        Func<Row, decimal>? prevExpense = prev is null ? null : r => prev.GetValueOrDefault(r.Id);
        var income = postable.Where(r => r.Class == AccountClass.Income).ToList();
        var expense = postable.Where(r => r.Class == AccountClass.Expense).ToList();

        // Closing journals are excluded: they would bring the year to zero.
        var (start, end) = (from, to);
        var closingLines = await (from l in db.Set<JournalLine>().AsNoTracking()
                                  join j in db.Set<Journal>().AsNoTracking() on l.JournalId equals j.Id
                                  where j.Kind == JournalKind.Closing && l.Date >= start && l.Date <= end && (branchId == null || l.BranchId == branchId)
                                  group l by l.AccountId into g
                                  select new { g.Key, B = g.Sum(l => l.Debit - l.Credit) }).ToDictionaryAsync(x => x.Key, x => x.B, ct).ConfigureAwait(false);
        decimal Inc(Row r) => -(r.Balance - closingLines.GetValueOrDefault(r.Id));
        decimal Exp(Row r) => r.Balance - closingLines.GetValueOrDefault(r.Id);

        var list = new List<ReportRowDto>();
        list.AddRange(Section(W("Income", "Rendimentos", lang), income, byId, Inc, W("Total income", "Total dos rendimentos", lang), prevIncome));
        list.AddRange(Section(W("Expenses", "Gastos", lang), expense, byId, Exp, W("Total expenses", "Total dos gastos", lang), prevExpense));
        var net = income.Sum(Inc) - expense.Sum(Exp);
        list.Add(new ReportRowDto(W("Net result", "Resultado líquido", lang), Values(net, prev is null ? null : income.Sum(prevIncome!) - expense.Sum(prevExpense!)), 0, true));
        IReadOnlyList<string> columns = compare ? [$"{from:dd/MM/yy}–{to:dd/MM/yy}", $"{prevTo.AddDays(-days):dd/MM/yy}–{prevTo:dd/MM/yy}"] : [W("Amount", "Valor", lang)];
        return new ReportDto("pnl", W("Profit and loss", "Demonstração de resultados", lang), $"{from:dd/MM/yyyy} – {to:dd/MM/yyyy}", columns, list);
    }

    // ---- cash flow (direct, from the treasury movements) ---------------------------------------

    public async Task<ReportDto> CashFlowAsync(DateOnly from, DateOnly to, string lang, CancellationToken ct = default)
    {
        var opening = await db.Set<MoneyMovement>().AsNoTracking().Where(m => m.BusinessDate < from)
            .SumAsync(m => m.Direction == MoneyDirection.In ? m.Amount : -m.Amount, ct).ConfigureAwait(false);
        var moves = await db.Set<MoneyMovement>().AsNoTracking().Where(m => m.BusinessDate >= from && m.BusinessDate <= to && m.Kind != MoneyKind.Transfer)
            .GroupBy(m => new { m.Kind, m.Direction }).Select(g => new { g.Key.Kind, g.Key.Direction, Sum = g.Sum(m => m.Amount) }).ToListAsync(ct).ConfigureAwait(false);
        string Name(MoneyKind k) => k switch
        {
            MoneyKind.PosSale => W("POS sales", "Vendas POS", lang),
            MoneyKind.PosRefund or MoneyKind.PosVoid => W("POS refunds and voids", "Devoluções e anulações POS", lang),
            MoneyKind.CustomerReceipt => W("Customer receipts", "Recebimentos de clientes", lang),
            MoneyKind.SupplierPayment => W("Supplier payments", "Pagamentos a fornecedores", lang),
            MoneyKind.Expense => W("Expenses paid from the till", "Despesas pagas pela caixa", lang),
            MoneyKind.Payment => W("Other payments and expenses", "Outros pagamentos e despesas", lang),
            MoneyKind.Receipt => W("Other receipts", "Outros recebimentos", lang),
            MoneyKind.OverShort or MoneyKind.FloatAdjust => W("Cash over / short", "Sobras / quebras de caixa", lang),
            MoneyKind.CashIn or MoneyKind.CashDrop => W("Cash in / drops (unpaired)", "Entradas / sangrias de caixa", lang),
            _ => W("Opening", "Abertura", lang),
        };
        var list = new List<ReportRowDto> { new(W("Cash at the start", "Disponível no início", lang), [opening], 0, true), new(W("Money in", "Entradas", lang), [], 0, false) };
        var inflows = moves.Where(m => m.Direction == MoneyDirection.In).GroupBy(m => Name(m.Kind)).Select(g => (g.Key, g.Sum(x => x.Sum))).ToList();
        list.AddRange(inflows.Select(i => new ReportRowDto(i.Key, [i.Item2], 2, false)));
        list.Add(new ReportRowDto(W("Total in", "Total das entradas", lang), [inflows.Sum(i => i.Item2)], 1, true));
        list.Add(new ReportRowDto(W("Money out", "Saídas", lang), [], 0, false));
        var outflows = moves.Where(m => m.Direction == MoneyDirection.Out).GroupBy(m => Name(m.Kind)).Select(g => (g.Key, g.Sum(x => x.Sum))).ToList();
        list.AddRange(outflows.Select(o => new ReportRowDto(o.Key, [-o.Item2], 2, false)));
        list.Add(new ReportRowDto(W("Total out", "Total das saídas", lang), [-outflows.Sum(o => o.Item2)], 1, true));
        list.Add(new ReportRowDto(W("Cash at the end", "Disponível no fim", lang), [opening + inflows.Sum(i => i.Item2) - outflows.Sum(o => o.Item2)], 0, true));
        return new ReportDto("cash_flow", W("Cash flow", "Fluxos de caixa", lang), $"{from:dd/MM/yyyy} – {to:dd/MM/yyyy}", [W("Amount", "Valor", lang)], list);
    }

    // ---- ageing ------------------------------------------------------------------------------

    /// <summary>
    /// Open amounts per customer (or supplier) by how long past due: credits pay the oldest items
    /// first. Buckets: not due, 1–30, 31–60, 61–90, over 90 days.
    /// </summary>
    public async Task<ReportDto> AgeingAsync(bool receivable, DateOnly asOf, string lang, CancellationToken ct = default)
    {
        List<(Guid Party, DateOnly Date, DateOnly? Due, decimal Owed, decimal Paid)> entries;
        Dictionary<Guid, string> names;
        if (receivable)
        {
            entries = (await db.Set<CustomerEntry>().AsNoTracking().Where(e => e.Date <= asOf).ToListAsync(ct).ConfigureAwait(false))
                .Select(e => (e.CustomerId, e.Date, e.DueDate, e.Debit, e.Credit)).ToList();
            names = await db.Set<Customer>().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct).ConfigureAwait(false);
        }
        else
        {
            entries = (await db.Set<VendorEntry>().AsNoTracking().Where(e => e.Date <= asOf).ToListAsync(ct).ConfigureAwait(false))
                .Select(e => (e.VendorId, e.Date, e.DueDate, e.Credit, e.Debit)).ToList();
            names = await db.Set<Vendor>().AsNoTracking().ToDictionaryAsync(v => v.Id, v => v.Name, ct).ConfigureAwait(false);
        }

        var rows = new List<ReportRowDto>();
        var totals = new decimal[6];
        foreach (var party in entries.GroupBy(e => e.Party))
        {
            var paid = party.Sum(e => e.Paid);
            var buckets = new decimal[6];
            foreach (var item in party.Where(e => e.Owed > 0).OrderBy(e => e.Due ?? e.Date))
            {
                var open = Math.Max(0, item.Owed - paid);
                paid = Math.Max(0, paid - item.Owed);
                if (open == 0)
                {
                    continue;
                }

                var late = asOf.DayNumber - (item.Due ?? item.Date).DayNumber;
                buckets[late <= 0 ? 0 : late <= 30 ? 1 : late <= 60 ? 2 : late <= 90 ? 3 : 4] += open;
            }

            buckets[5] = buckets[..5].Sum() - paid; // an advance (unused credit) lowers the total
            if (buckets[5] == 0)
            {
                continue;
            }

            for (var i = 0; i < 6; i++)
            {
                totals[i] += buckets[i];
            }

            rows.Add(new ReportRowDto(names.GetValueOrDefault(party.Key) ?? "?", buckets.Select(b => (decimal?)b).ToList(), 2, false));
        }

        rows = [.. rows.OrderByDescending(r => r.Values[5])];
        rows.Add(new ReportRowDto(W("Total", "Total", lang), totals.Select(t => (decimal?)t).ToList(), 0, true));
        IReadOnlyList<string> columns = [W("Not due", "Não vencido", lang), "1–30", "31–60", "61–90", W("> 90 days", "> 90 dias", lang), W("Total", "Total", lang)];
        return new ReportDto(receivable ? "ageing_ar" : "ageing_ap", receivable ? W("Receivables ageing", "Antiguidade de saldos de clientes", lang)
            : W("Payables ageing", "Antiguidade de saldos de fornecedores", lang), $"{W("At", "Em", lang)} {asOf:dd/MM/yyyy}", columns, rows);
    }

    // ---- trial balance (as a report, for printing) ---------------------------------------------

    private async Task<ReportDto> TrialAsync(DateOnly from, DateOnly to, Guid? branchId, string lang, CancellationToken ct)
    {
        var tb = await accounting.TrialBalanceAsync(from, to, branchId, lang, ct).ConfigureAwait(false);
        var rows = tb.Rows.Select(r => new ReportRowDto(r.Name, [r.OpeningDebit - r.OpeningCredit, r.Debit, r.Credit, r.ClosingDebit - r.ClosingCredit], 2, false, r.Code)).ToList();
        rows.Add(new ReportRowDto(W("Total", "Total", lang), [null, tb.Rows.Sum(r => r.Debit), tb.Rows.Sum(r => r.Credit), tb.TotalDebit - tb.TotalCredit], 0, true));
        return new ReportDto("trial_balance", W("Trial balance", "Balancete", lang), $"{from:dd/MM/yyyy} – {to:dd/MM/yyyy}",
            [W("Opening", "Saldo inicial", lang), W("Debit", "Débito", lang), W("Credit", "Crédito", lang), W("Closing", "Saldo final", lang)], rows);
    }

    // ---- prints ------------------------------------------------------------------------------

    public async Task<RenderedDocument> PrintAsync(ReportDto r, CancellationToken ct = default)
    {
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        return Layouts.A4(b, r.Title, r.Subtitle, DateOnly.FromDateTime(DateTime.Now), c => c.Table(t =>
        {
            t.ColumnsDefinition(cd =>
            {
                cd.RelativeColumn();
                foreach (var _ in r.Columns)
                {
                    cd.ConstantColumn(r.Columns.Count > 3 ? 72 : 95);
                }
            });
            t.Cell().BorderBottom(0.8f).PaddingBottom(2).Text(string.Empty);
            foreach (var col in r.Columns)
            {
                t.Cell().BorderBottom(0.8f).PaddingBottom(2).AlignRight().Text(col).Bold().FontSize(8.5f);
            }

            foreach (var row in r.Rows)
            {
                var label = t.Cell().PaddingVertical(1.5f).PaddingLeft(row.Level * 10)
                    .Text(row.Code is { } code && row.Level == 2 ? $"{code}  {row.Label}" : row.Label);
                if (row.Level == 0 || row.IsTotal)
                {
                    label.Bold();
                }

                for (var i = 0; i < r.Columns.Count; i++)
                {
                    var v = i < row.Values.Count ? row.Values[i] : null;
                    var cell = t.Cell().PaddingVertical(1.5f);
                    if (row.IsTotal)
                    {
                        cell = cell.BorderTop(0.5f).BorderColor(Colors.Grey.Medium);
                    }

                    var text = cell.AlignRight().Text(v is { } amount ? Layouts.Money(amount, b.Language) : string.Empty);
                    if (row.IsTotal)
                    {
                        text.Bold();
                    }
                }
            }
        }));
    }

    /// <summary>Journal voucher (#41): header, lines, totals, posted by / approved by.</summary>
    public async Task<RenderedDocument?> JournalVoucherAsync(Guid id, string lang, CancellationToken ct = default)
    {
        var j = await accounting.JournalAsync(id, lang, ct).ConfigureAwait(false);
        if (j is null)
        {
            return null;
        }

        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        string L(string en, string pt) => W(en, pt, b.Language);
        return Layouts.A4(b, L("Journal voucher", "Documento de lançamento"), j.Summary.Number, j.Summary.Date, c => c.Column(col =>
        {
            col.Spacing(4);
            col.Item().Text(j.Summary.Description).Bold();
            if (j.Summary.Reference is { } reference)
            {
                col.Item().Text($"{L("Reference", "Referência")}: {reference}");
            }

            if (j.Summary.Status == 1)
            {
                col.Item().Text(L("REVERSED", "ESTORNADO")).FontColor(Colors.Red.Medium).Bold();
            }

            col.Item().PaddingTop(6).Table(t =>
            {
                t.ColumnsDefinition(cd =>
                {
                    cd.ConstantColumn(60);
                    cd.RelativeColumn(2);
                    cd.RelativeColumn(2);
                    cd.ConstantColumn(85);
                    cd.ConstantColumn(85);
                });
                foreach (var (h, right) in new[] { (L("Account", "Conta"), false), (L("Name", "Nome"), false), (L("Details", "Detalhe"), false), (L("Debit", "Débito"), true),
                             (L("Credit", "Crédito"), true) })
                {
                    var cell = t.Cell().BorderBottom(0.8f).PaddingBottom(2);
                    (right ? cell.AlignRight() : cell).Text(h).Bold();
                }

                foreach (var l in j.Lines)
                {
                    t.Cell().PaddingVertical(2).Text(l.AccountCode);
                    t.Cell().PaddingVertical(2).Text(l.AccountName);
                    t.Cell().PaddingVertical(2).Text(l.Description ?? string.Empty);
                    t.Cell().PaddingVertical(2).AlignRight().Text(l.Debit == 0 ? string.Empty : Layouts.Money(l.Debit, b.Language));
                    t.Cell().PaddingVertical(2).AlignRight().Text(l.Credit == 0 ? string.Empty : Layouts.Money(l.Credit, b.Language));
                }

                t.Cell().ColumnSpan(3).PaddingTop(3).AlignRight().Text(L("Total", "Total")).Bold();
                t.Cell().PaddingTop(3).AlignRight().Text(Layouts.Money(j.Lines.Sum(l => l.Debit), b.Language)).Bold();
                t.Cell().PaddingTop(3).AlignRight().Text(Layouts.Money(j.Lines.Sum(l => l.Credit), b.Language)).Bold();
            });
            col.Item().PaddingTop(40).Row(r =>
            {
                r.RelativeItem().Column(s => { s.Item().LineHorizontal(0.5f); s.Item().Text(L("Prepared by", "Preparado por")).FontSize(8); });
                r.ConstantItem(40);
                r.RelativeItem().Column(s => { s.Item().LineHorizontal(0.5f); s.Item().Text(L("Approved by", "Aprovado por")).FontSize(8); });
            });
        }));
    }
}
