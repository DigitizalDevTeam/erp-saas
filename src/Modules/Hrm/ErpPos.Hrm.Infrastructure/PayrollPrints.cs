using System.Globalization;
using ErpPos.Hrm.Contracts;
using ErpPos.Hrm.Domain;
using ErpPos.Platform.Data;
using ErpPos.Platform.Documents;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace ErpPos.Hrm.Infrastructure;

/// <summary>Payroll prints (PHASE-07): #75 payslip, #76 payroll summary (all payslips of a run), #77 monthly IRPS / INSS report.</summary>
public sealed class PayrollPrints(ErpPosDbContext db, PayrollService payroll, IDocumentBrandingSource branding)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public async Task<RenderedDocument?> PayslipAsync(Guid payslipId, CancellationToken ct = default)
    {
        var slips = await payroll.PayslipsAsync([], payslipId, ct).ConfigureAwait(false);
        var slip = slips.Count > 0 ? slips[0] : null;
        if (slip is null)
        {
            return null;
        }

        var runId = await db.Set<Payslip>().AsNoTracking().Where(p => p.Id == payslipId).Select(p => p.RunId).FirstAsync(ct).ConfigureAwait(false);
        var run = await db.Set<PayrollRun>().AsNoTracking().FirstAsync(r => r.Id == runId, ct).ConfigureAwait(false);
        return await RenderAsync(run, [slip], ct).ConfigureAwait(false);
    }

    public async Task<RenderedDocument?> RunAsync(Guid runId, CancellationToken ct = default)
    {
        var run = await db.Set<PayrollRun>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId, ct).ConfigureAwait(false);
        if (run is null)
        {
            return null;
        }

        return await RenderAsync(run, await payroll.PayslipsAsync([runId], null, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
    }

    private async Task<RenderedDocument> RenderAsync(PayrollRun run, IReadOnlyList<PayslipDto> slips, CancellationToken ct)
    {
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var pt = b.Language.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        string W(string en, string p) => pt ? p : en;
        string M(decimal v) => Layouts.Money(v, b.Language);
        var empIds = slips.Select(s => s.EmployeeId).ToList();
        var employees = await db.Set<Employee>().AsNoTracking().Where(e => empIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct).ConfigureAwait(false);
        var designations = await db.Set<Designation>().AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Name, ct).ConfigureAwait(false);
        var month = run.Period.ToString(pt ? "MMMM yyyy" : "MMMM yyyy", pt ? CultureInfo.GetCultureInfo("pt-PT") : Inv);
        var title = slips.Count == 1 ? W("Payslip", "Recibo de vencimento") : W("Payroll", "Folha de salários");

        string LineName(PayslipLineDto l) => l.Kind switch
        {
            PayrollService.LineBasic => W("Basic salary", "Salário base"),
            PayrollService.LineInssEmployee => "INSS (3%)",
            PayrollService.LineIrps => "IRPS",
            PayrollService.LineInssEmployer => W("INSS (company)", "INSS (entidade)"),
            PayrollService.LineCompanyIrps => W("IRPS (company)", "IRPS (entidade)"),
            _ => l.Name,
        };

        static bool IsEarning(int kind) => kind is PayrollService.LineBasic or (int)PayComponentKind.Allowance or (int)PayComponentKind.Commission
            or (int)PayComponentKind.OtherPayment or (int)PayComponentKind.Overtime;
        static bool IsDeduction(int kind) => kind is PayrollService.LineLoan or (int)PayComponentKind.Deduction or PayrollService.LineInssEmployee or PayrollService.LineIrps;

        return Layouts.A4(b, title, run.Number, run.Period.AddMonths(1).AddDays(-1), c => c.Column(col =>
        {
            var first = true;
            foreach (var s in slips)
            {
                if (!first)
                {
                    col.Item().PageBreak();
                }

                first = false;
                var e = employees.GetValueOrDefault(s.EmployeeId);
                col.Item().PaddingBottom(6).Text($"{W("Month", "Mês")}: {month}").Bold();
                col.Item().Table(t =>
                {
                    t.ColumnsDefinition(cd =>
                    {
                        cd.RelativeColumn();
                        cd.RelativeColumn();
                    });
                    void Pair(string k, string? v) => t.Cell().PaddingVertical(1).Text(txt =>
                    {
                        txt.Span(k + ": ").FontSize(9).SemiBold();
                        txt.Span(v ?? "").FontSize(9);
                    });
                    Pair(W("Employee", "Funcionário"), $"{s.Code} {s.FullName}");
                    Pair(W("Position", "Cargo"), e?.DesignationId is { } d ? designations.GetValueOrDefault(d) : null);
                    Pair("NUIT", e?.TaxNumber);
                    Pair(W("INSS no.", "N.º INSS"), e?.SocialSecurityNumber);
                    Pair(W("Dependants", "Dependentes"), s.Dependants.ToString(Inv));
                    Pair(W("Bank account", "Conta bancária"), e?.Nib ?? e?.AccountNumber);
                });

                col.Item().PaddingTop(10).Row(row =>
                {
                    void Block(IContainer box, string head, IEnumerable<PayslipLineDto> lines, string totalLabel, decimal total)
                    {
                        box.Border(0.5f).Padding(6).Column(bc =>
                        {
                            bc.Item().Text(head).Bold();
                            foreach (var l in lines.Where(l => l.Amount != 0))
                            {
                                bc.Item().Row(r =>
                                {
                                    r.RelativeItem().Text(LineName(l)).FontSize(9);
                                    r.ConstantItem(80).AlignRight().Text(M(l.Amount)).FontSize(9);
                                });
                            }

                            bc.Item().BorderTop(0.5f).PaddingTop(2).Row(r =>
                            {
                                r.RelativeItem().Text(totalLabel).Bold().FontSize(9);
                                r.ConstantItem(80).AlignRight().Text(M(total)).Bold().FontSize(9);
                            });
                        });
                    }

                    Block(row.RelativeItem(), W("Earnings", "Remunerações"), s.Lines.Where(l => IsEarning(l.Kind)), W("Gross", "Total ilíquido"), s.Gross);
                    row.ConstantItem(10);
                    Block(row.RelativeItem(), W("Deductions", "Descontos"), s.Lines.Where(l => IsDeduction(l.Kind)), W("Total deductions", "Total descontos"),
                        s.Loans + s.Deductions + s.InssEmployee + s.Irps);
                });

                col.Item().PaddingTop(10).AlignRight().Text($"{W("Net pay", "Líquido a receber")}: {M(s.Net)}").Bold().FontSize(13);
                col.Item().PaddingTop(4).Text(
                        $"{W("Company contributions", "Encargos da entidade")}: INSS {M(s.InssEmployer)}" + (s.CompanyCovered != 0 ? $" · IRPS {M(s.CompanyCovered)}" : ""))
                    .FontSize(8).FontColor("#666666");
                col.Item().PaddingTop(40).Row(r =>
                {
                    r.RelativeItem().Column(x =>
                    {
                        x.Item().BorderBottom(0.5f).Height(1);
                        x.Item().AlignCenter().Text(W("Employer", "Entidade patronal")).FontSize(8);
                    });
                    r.ConstantItem(40);
                    r.RelativeItem().Column(x =>
                    {
                        x.Item().BorderBottom(0.5f).Height(1);
                        x.Item().AlignCenter().Text(W("Employee", "Funcionário")).FontSize(8);
                    });
                });
            }

            if (slips.Count > 1)
            {
                col.Item().PageBreak();
                col.Item().Text($"{W("Summary", "Resumo")} – {month}").Bold().FontSize(12);
                col.Item().PaddingTop(6).Table(t =>
                {
                    t.ColumnsDefinition(cd =>
                    {
                        cd.RelativeColumn(3);
                        for (var i = 0; i < 6; i++)
                        {
                            cd.RelativeColumn(2);
                        }
                    });
                    foreach (var h in new[] { W("Employee", "Funcionário"), W("Gross", "Ilíquido"), W("Loans/ded.", "Emprést./desc."), "INSS", "IRPS", W("Net", "Líquido"), W("INSS co.", "INSS ent.") })
                    {
                        t.Cell().BorderBottom(0.8f).PaddingBottom(2).Text(h).Bold().FontSize(8);
                    }

                    foreach (var s in slips)
                    {
                        t.Cell().PaddingVertical(1).Text($"{s.Code} {s.FullName}").FontSize(8);
                        foreach (var v in new[] { s.Gross, s.Loans + s.Deductions, s.InssEmployee, s.Irps, s.Net, s.InssEmployer })
                        {
                            t.Cell().PaddingVertical(1).AlignRight().Text(M(v)).FontSize(8);
                        }
                    }

                    t.Cell().BorderTop(0.5f).Text(W("Total", "Total")).Bold().FontSize(8);
                    foreach (var v in new[] { slips.Sum(s => s.Gross), slips.Sum(s => s.Loans + s.Deductions), slips.Sum(s => s.InssEmployee), slips.Sum(s => s.Irps),
                                 slips.Sum(s => s.Net), slips.Sum(s => s.InssEmployer) })
                    {
                        t.Cell().BorderTop(0.5f).AlignRight().Text(M(v)).Bold().FontSize(8);
                    }
                });
            }
        }));
    }

    /// <summary>Monthly IRPS and INSS per employee: the working paper for the monthly returns.</summary>
    public async Task<RenderedDocument> TaxReportAsync(int year, int month, CancellationToken ct = default)
    {
        var r = await payroll.TaxReportAsync(year, month, ct).ConfigureAwait(false);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var pt = b.Language.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        string W(string en, string p) => pt ? p : en;
        string M(decimal v) => Layouts.Money(v, b.Language);
        var period = new DateOnly(year, month, 1);
        return Layouts.A4(b, W("Payroll taxes – IRPS and INSS", "Impostos sobre salários – IRPS e INSS"), period.ToString("MM/yyyy", Inv), period.AddMonths(1).AddDays(-1),
            c => c.Column(col =>
            {
                col.Item().Table(t =>
                {
                    t.ColumnsDefinition(cd =>
                    {
                        cd.RelativeColumn(3);
                        cd.RelativeColumn(1.5f);
                        cd.RelativeColumn(1.5f);
                        cd.ConstantColumn(28);
                        for (var i = 0; i < 5; i++)
                        {
                            cd.RelativeColumn(1.6f);
                        }
                    });
                    foreach (var h in new[] { W("Employee", "Funcionário"), "NUIT", W("INSS no.", "N.º INSS"), W("Dep.", "Dep."), W("Gross", "Ilíquido"),
                                 W("INSS base", "Base INSS"), "INSS 3%", W("INSS co.", "INSS ent."), "IRPS" })
                    {
                        t.Cell().BorderBottom(0.8f).PaddingBottom(2).Text(h).Bold().FontSize(7.5f);
                    }

                    foreach (var x in r.Rows)
                    {
                        t.Cell().PaddingVertical(1).Text($"{x.Code} {x.FullName}").FontSize(7.5f);
                        t.Cell().PaddingVertical(1).Text(x.TaxNumber ?? "").FontSize(7.5f);
                        t.Cell().PaddingVertical(1).Text(x.SocialSecurityNumber ?? "").FontSize(7.5f);
                        t.Cell().PaddingVertical(1).AlignRight().Text(x.Dependants.ToString(Inv)).FontSize(7.5f);
                        foreach (var v in new[] { x.Gross, x.InssBase, x.InssEmployee, x.InssEmployer, x.Irps + x.CompanyCovered })
                        {
                            t.Cell().PaddingVertical(1).AlignRight().Text(M(v)).FontSize(7.5f);
                        }
                    }

                    t.Cell().ColumnSpan(4).BorderTop(0.5f).Text(W("Total", "Total")).Bold().FontSize(7.5f);
                    foreach (var v in new[] { r.Gross, r.Rows.Sum(x => x.InssBase), r.InssEmployee, r.InssEmployer, r.Irps + r.CompanyCovered })
                    {
                        t.Cell().BorderTop(0.5f).AlignRight().Text(M(v)).Bold().FontSize(7.5f);
                    }
                });
                col.Item().PaddingTop(12).Text($"{W("IRPS to pay", "IRPS a entregar")}: {M(r.Irps + r.CompanyCovered)}").Bold();
                col.Item().Text($"{W("INSS to pay", "INSS a entregar")}: {M(r.InssEmployee + r.InssEmployer)}").Bold();
            }));
    }
}
