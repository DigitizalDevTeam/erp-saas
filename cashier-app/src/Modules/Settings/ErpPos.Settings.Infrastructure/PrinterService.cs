using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.Settings.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Settings.Infrastructure;

/// <summary>
/// Printers on the server PC shared with the other PCs on the LAN. The admin picks which ones
/// are shared; any logged-in PC can then send rendered pages to them and the server prints.
/// </summary>
public sealed class PrinterService(ErpPosDbContext db, IServerPrinterDriver driver)
{
    public const int MaxPages = 100;
    public const int MaxCopies = 10;

    /// <summary>All printers installed on the server, with their share setting (admin screen).</summary>
    public async Task<IReadOnlyList<ServerPrinterDto>> ListServerAsync(CancellationToken ct = default)
    {
        var saved = await db.Set<SharedPrinter>().AsNoTracking().Where(p => !p.IsDeleted)
            .ToDictionaryAsync(p => p.PrinterName, StringComparer.OrdinalIgnoreCase, ct).ConfigureAwait(false);
        return driver.ListInstalled()
            .Select(p => saved.TryGetValue(p.Name, out var s)
                ? new ServerPrinterDto(p.Name, s.Label, s.IsShared, p.IsDefault, p.IsOnline)
                : new ServerPrinterDto(p.Name, p.Name, false, p.IsDefault, p.IsOnline))
            .OrderByDescending(p => p.IsShared).ThenBy(p => p.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Only shared printers that are still installed (what the other PCs see).</summary>
    public async Task<IReadOnlyList<ServerPrinterDto>> ListSharedAsync(CancellationToken ct = default) =>
        (await ListServerAsync(ct).ConfigureAwait(false)).Where(p => p.IsShared).ToList();

    public async Task<SettingsResult> SaveAsync(SaveSharedPrinterRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!driver.ListInstalled().Any(p => string.Equals(p.Name, request.PrinterName, StringComparison.OrdinalIgnoreCase)))
        {
            return SettingsResult.Fail("printer.not_found", "This printer is not installed on the server PC.");
        }

        var label = string.IsNullOrWhiteSpace(request.Label) ? request.PrinterName.Trim() : request.Label.Trim();
        if (label.Length > 80)
        {
            return SettingsResult.Fail("printer.label", "The name can have at most 80 characters.");
        }

        var row = await db.Set<SharedPrinter>().FirstOrDefaultAsync(p => p.PrinterName == request.PrinterName, ct).ConfigureAwait(false);
        if (row is null)
        {
            row = new SharedPrinter(request.PrinterName);
            db.Add(row);
        }

        row.Label = label;
        row.IsShared = request.IsShared;
        row.IsDeleted = false;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return SettingsResult.Ok(row.Id);
    }

    /// <param name="allowUnshared">Admin test page: any installed printer.</param>
    public async Task<ServerPrintResult> PrintAsync(ServerPrintRequest request, bool allowUnshared = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var all = await ListServerAsync(ct).ConfigureAwait(false);
        var shared = allowUnshared ? all : all.Where(p => p.IsShared).ToList();
        var printer = shared.FirstOrDefault(p => string.Equals(p.PrinterName, request.PrinterName, StringComparison.OrdinalIgnoreCase));
        if (printer is null)
        {
            return new ServerPrintResult(false, "printer.not_shared", "This printer is not shared on the server.");
        }

        if (request.PagesPngBase64 is null || request.PagesPngBase64.Count is 0 or > MaxPages)
        {
            return new ServerPrintResult(false, "printer.pages", $"Send between 1 and {MaxPages} pages.");
        }

        if (request.RasterDpi is < 72 or > 1200)
        {
            return new ServerPrintResult(false, "printer.dpi", "Invalid page resolution.");
        }

        var pages = new List<byte[]>(request.PagesPngBase64.Count);
        foreach (var page in request.PagesPngBase64)
        {
            try
            {
                pages.Add(Convert.FromBase64String(page));
            }
            catch (FormatException)
            {
                return new ServerPrintResult(false, "printer.pages", "A page could not be read.");
            }
        }

        var copies = Math.Clamp(request.Copies, 1, MaxCopies);
        var title = string.IsNullOrWhiteSpace(request.Title) ? "ERPPOS" : request.Title.Trim();
        var error = await driver.PrintAsync(printer.PrinterName, title, pages, request.RasterDpi, copies, ct).ConfigureAwait(false);
        return error is null
            ? new ServerPrintResult(true, null, null)
            : new ServerPrintResult(false, "printer.failed", error);
    }
}
