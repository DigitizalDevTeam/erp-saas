using System.Globalization;
using ErpPos.Platform.Documents;
using QuestPDF.Fluent;

namespace ErpPos.Hrm.Infrastructure;

/// <summary>Time prints (PHASE-07): #80 monthly attendance report, #81 leave report (balances per employee and type).</summary>
public sealed class TimePrints(TimeService time, IDocumentBrandingSource branding)
{
    private static string Hm(int minutes) => $"{minutes / 60}:{minutes % 60:00}";

    public async Task<RenderedDocument> MonthReportAsync(int year, int month, Guid? branchId, CancellationToken ct = default)
    {
        var rows = await time.MonthReportAsync(year, month, branchId, ct).ConfigureAwait(false);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var pt = b.Language.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        string W(string en, string p) => pt ? p : en;
        var period = new DateOnly(year, month, 1);
        return Layouts.A4(b, W("Attendance report", "Relatório de assiduidade"), period.ToString("MM/yyyy", CultureInfo.InvariantCulture), period.AddMonths(1).AddDays(-1),
            c => c.Table(t =>
            {
                t.ColumnsDefinition(cd =>
                {
                    cd.RelativeColumn(3);
                    for (var i = 0; i < 8; i++)
                    {
                        cd.RelativeColumn();
                    }
                });
                foreach (var h in new[] { W("Employee", "Funcionário"), W("Present", "Presente"), W("Half", "Meio dia"), W("Absent", "Falta"), W("Leave", "Licença"),
                             W("Holiday", "Feriado"), W("Late", "Atraso"), W("Early", "Saída cedo"), W("Overtime", "Horas extra") })
                {
                    t.Cell().BorderBottom(0.8f).PaddingBottom(2).Text(h).Bold().FontSize(8);
                }

                foreach (var r in rows)
                {
                    t.Cell().PaddingVertical(1).Text($"{r.Code} {r.FullName}").FontSize(8);
                    foreach (var v in new[] { r.Present.ToString(CultureInfo.InvariantCulture), r.HalfDays.ToString(CultureInfo.InvariantCulture),
                                 r.Absent.ToString(CultureInfo.InvariantCulture), r.Leave.ToString(CultureInfo.InvariantCulture), r.Holidays.ToString(CultureInfo.InvariantCulture),
                                 Hm(r.LateMinutes), Hm(r.EarlyMinutes), Hm(r.OvertimeMinutes) })
                    {
                        t.Cell().PaddingVertical(1).AlignRight().Text(v).FontSize(8);
                    }
                }
            }));
    }

    public async Task<RenderedDocument> LeaveReportAsync(int year, CancellationToken ct = default)
    {
        var rows = await time.BalancesAsync(year, ct).ConfigureAwait(false);
        var b = await branding.GetAsync(ct).ConfigureAwait(false);
        var pt = b.Language.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        string W(string en, string p) => pt ? p : en;
        return Layouts.A4(b, W("Leave report", "Relatório de licenças"), year.ToString(CultureInfo.InvariantCulture), new DateOnly(year, 12, 31), c => c.Table(t =>
        {
            t.ColumnsDefinition(cd =>
            {
                cd.RelativeColumn(3);
                cd.RelativeColumn(2);
                for (var i = 0; i < 4; i++)
                {
                    cd.RelativeColumn();
                }
            });
            foreach (var h in new[] { W("Employee", "Funcionário"), W("Leave type", "Tipo de licença"), W("Allowed", "Direito"), W("Taken", "Gozados"), W("Pending", "Pendentes"), W("Left", "Saldo") })
            {
                t.Cell().BorderBottom(0.8f).PaddingBottom(2).Text(h).Bold().FontSize(8);
            }

            foreach (var r in rows.Where(r => r.Allowed > 0 || r.Taken > 0 || r.Pending > 0))
            {
                t.Cell().PaddingVertical(1).Text($"{r.Code} {r.FullName}").FontSize(8);
                t.Cell().PaddingVertical(1).Text(r.LeaveType).FontSize(8);
                foreach (var v in new[] { r.Allowed, r.Taken, r.Pending, r.Left })
                {
                    t.Cell().PaddingVertical(1).AlignRight().Text(v.ToString(CultureInfo.InvariantCulture)).FontSize(8);
                }
            }
        }));
    }
}
