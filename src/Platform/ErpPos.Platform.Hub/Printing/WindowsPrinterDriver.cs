using System.Drawing;
using System.Drawing.Printing;
using ErpPos.Settings.Contracts;

namespace ErpPos.Platform.Hub.Printing;

/// <summary>
/// Prints on the printers installed in Windows on the server PC. Pages arrive as images from the
/// document engine and are drawn at their real size (page pixels / dpi), so a print from another
/// PC looks exactly like a print from this one. Jobs run one at a time and without any dialog,
/// because the Hub can run as a service.
/// </summary>
internal sealed partial class WindowsPrinterDriver(ILogger<WindowsPrinterDriver> logger, IConfiguration configuration) : IServerPrinterDriver, IDisposable
{
    /// <summary>Pages narrower than this are receipts: the paper size follows the page.</summary>
    private const double RollMaxWidthMm = 100;

    private readonly SemaphoreSlim _queue = new(1, 1);

    /// <summary>
    /// Test mode (config "Printing:ToFileDirectory"): jobs go to files through "Microsoft Print to
    /// PDF" instead of paper, and that printer is listed. Never set on a real server.
    /// </summary>
    private readonly string? _toFileDirectory = configuration["Printing:ToFileDirectory"];

    public IReadOnlyList<InstalledPrinter> ListInstalled()
    {
        var defaultName = new PrinterSettings().PrinterName;
        var list = new List<InstalledPrinter>();
        foreach (string name in PrinterSettings.InstalledPrinters)
        {
            if (PromptsOnServer(name) && !(_toFileDirectory is not null && IsPrintToPdf(name)))
            {
                continue;
            }

            var online = new PrinterSettings { PrinterName = name }.IsValid;
            list.Add(new InstalledPrinter(name, string.Equals(name, defaultName, StringComparison.OrdinalIgnoreCase), online));
        }

        return list;
    }

    public async Task<string?> PrintAsync(string printerName, string title, IReadOnlyList<byte[]> pagesPng, int rasterDpi, int copies, CancellationToken cancellationToken = default)
    {
        await _queue.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Print(printerName, title, pagesPng, rasterDpi, copies), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _queue.Release();
        }
    }

    public void Dispose() => _queue.Dispose();

    private string? Print(string printerName, string title, IReadOnlyList<byte[]> pagesPng, int rasterDpi, int copies)
    {
        var streams = new List<MemoryStream>();
        var images = new List<Image>();
        try
        {
            foreach (var png in pagesPng)
            {
                var stream = new MemoryStream(png, writable: false);
                streams.Add(stream);
                images.Add(Image.FromStream(stream));
            }
        }
        catch (ArgumentException)
        {
            Dispose(images, streams);
            return "A page is not a valid image.";
        }

        try
        {
            using var document = new PrintDocument
            {
                DocumentName = title,
                PrintController = new StandardPrintController(),
                OriginAtMargins = false,
            };
            document.PrinterSettings.PrinterName = printerName;
            if (!document.PrinterSettings.IsValid)
            {
                return "The printer is not available on the server PC.";
            }

            if (_toFileDirectory is not null && IsPrintToPdf(printerName))
            {
                Directory.CreateDirectory(_toFileDirectory);
                document.PrinterSettings.PrintToFile = true;
                document.PrinterSettings.PrintFileName = Path.Combine(_toFileDirectory, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}.pdf");
            }

            document.PrinterSettings.Copies = (short)copies;
            document.PrinterSettings.Collate = true;
            document.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);

            var first = images[0];
            var widthMm = first.Width * 25.4 / rasterDpi;
            if (widthMm <= RollMaxWidthMm)
            {
                // Receipt roll: the paper is as long as the receipt.
                document.DefaultPageSettings.PaperSize = new PaperSize("ERPPOS roll", Hundredths(first.Width, rasterDpi), Hundredths(first.Height, rasterDpi));
            }

            var index = 0;
            document.PrintPage += (_, e) =>
            {
                var g = e.Graphics!;
                g.PageUnit = GraphicsUnit.Display; // 1/100 inch
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;

                // Origin is the printable area; move it back to the paper edge so the page
                // margins from the document engine land where they were designed.
                g.TranslateTransform(-e.PageSettings.HardMarginX, -e.PageSettings.HardMarginY);
                var image = images[index];
                g.DrawImage(image, 0, 0, Hundredths(image.Width, rasterDpi), Hundredths(image.Height, rasterDpi));

                index++;
                e.HasMorePages = index < images.Count;
                if (!e.HasMorePages)
                {
                    index = 0; // next copy starts again at page 1
                }
            };

            document.Print();
            LogPrinted(logger, title, printerName, images.Count, copies);
            return null;
        }
        catch (Exception ex) when (ex is InvalidPrinterException or System.ComponentModel.Win32Exception or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            LogFailed(logger, ex, title, printerName);
            return ex.Message;
        }
        finally
        {
            Dispose(images, streams);
        }
    }

    /// <summary>
    /// Printers that open a window on the server PC to ask for a file name or fax number (Print to
    /// PDF, XPS writer, Fax). Nobody sits at the server to answer, so they are not offered.
    /// </summary>
    private static bool PromptsOnServer(string name)
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Print\Printers\{name}");
        var port = key?.GetValue("Port") as string;
        return port is not null && (port.StartsWith("PORTPROMPT", StringComparison.OrdinalIgnoreCase)
            || port.StartsWith("SHRFAX", StringComparison.OrdinalIgnoreCase)
            || port.StartsWith("XPSPort", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsPrintToPdf(string name) => string.Equals(name, "Microsoft Print to PDF", StringComparison.OrdinalIgnoreCase);

    private static int Hundredths(int pixels, int dpi) => (int)Math.Round(pixels * 100.0 / dpi);

    private static void Dispose(List<Image> images, List<MemoryStream> streams)
    {
        images.ForEach(i => i.Dispose());
        streams.ForEach(s => s.Dispose());
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Printed \"{Title}\" on {Printer}: {Pages} page(s) x {Copies}")]
    private static partial void LogPrinted(ILogger logger, string title, string printer, int pages, int copies);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Printing \"{Title}\" on {Printer} failed")]
    private static partial void LogFailed(ILogger logger, Exception ex, string title, string printer);
}
