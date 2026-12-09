using System.IO;
using System.Net.Http;
using System.Printing;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Printing;

/// <summary>A decoded page image with its real size in WPF units (1/96 inch).</summary>
public sealed record PrintPage(BitmapSource Image, double WidthDip, double HeightDip);

/// <summary>
/// A printer choice: the Windows dialog, a printer on this PC, or a printer shared by the server
/// PC. <see cref="PrintTargetKind.Default"/> here means "choose in the Windows dialog".
/// </summary>
public sealed record PrintTarget(string Label, PrintTargetKind Kind, string? PrinterName, string? PlainName = null)
{
    public static PrintTarget Choose() => new(LocalizationManager.Instance["Print_ThisPc"], PrintTargetKind.Default, null);

    public bool Matches(PrintTargetKind kind, string? printerName) =>
        Kind == kind && string.Equals(PrinterName, printerName, StringComparison.OrdinalIgnoreCase);

    /// <summary>What screen readers and UI Automation announce for the list item.</summary>
    public override string ToString() => Label;
}

/// <summary>
/// Prints rendered documents on this PC following its printer settings (Settings → Printers →
/// This PC): each print slot can go straight to a printer here or on the server without the
/// preview, with a number of copies; otherwise the preview opens with that printer selected.
/// </summary>
public sealed class DocumentPrinter(IdentityApi api)
{
    private IReadOnlyList<DevicePrinterDto>? _settings;

    /// <summary>Printers installed on this PC (local and network connections).</summary>
    public static IReadOnlyList<string> LocalPrinters()
    {
        try
        {
            using var server = new LocalPrintServer();
            return server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections])
                .Select(q => q.FullName).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (PrintSystemException)
        {
            return [];
        }
    }

    /// <summary>All choices: Windows dialog, this PC's printers, the server's shared printers.</summary>
    public async Task<IReadOnlyList<PrintTarget>> GetTargetsAsync()
    {
        var t = LocalizationManager.Instance;
        var list = new List<PrintTarget> { PrintTarget.Choose() };
        list.AddRange(LocalPrinters().Select(n => new PrintTarget(string.Format(t.Culture, t["Print_OnThisPc"], n), PrintTargetKind.ThisPc, n, n)));
        try
        {
            foreach (var p in await api.GetAsync<List<ServerPrinterDto>>(PrinterApi.SharedPrinters).ConfigureAwait(true) ?? [])
            {
                list.Add(new PrintTarget(string.Format(t.Culture, t["Print_OnServer"], p.Label), PrintTargetKind.Server, p.PrinterName, p.Label));
            }
        }
        catch (HttpRequestException)
        {
            // Server unreachable: this PC's printers still work.
        }

        return list;
    }

    public async Task<IReadOnlyList<DevicePrinterDto>> GetSettingsAsync(bool refresh = false)
    {
        if (_settings is null || refresh)
        {
            try
            {
                _settings = await api.GetAsync<List<DevicePrinterDto>>(DevicePrinterApi.ThisPc).ConfigureAwait(true) ?? [];
            }
            catch (HttpRequestException)
            {
                _settings ??= [];
            }
        }

        return _settings;
    }

    /// <summary>Call after the settings screen saved, so the next print uses the new printers.</summary>
    public void Invalidate() => _settings = null;

    /// <summary>The effective setting of a slot: its own printer, or the default of its paper.</summary>
    public async Task<DevicePrinterDto?> ResolveAsync(string slot)
    {
        var settings = await GetSettingsAsync().ConfigureAwait(true);
        var own = settings.FirstOrDefault(s => s.Slot == slot);
        if (own is { Kind: not PrintTargetKind.Default } || PrintSlots.IsDefault(slot))
        {
            return own;
        }

        var fallback = settings.FirstOrDefault(s => s.Slot == PrintSlots.DefaultFor(slot));
        return fallback is null ? own : fallback with { Slot = slot, AutoPrint = own?.AutoPrint ?? false };
    }

    /// <summary>
    /// Print a document through its slot: silently when the PC is set up that way, otherwise in
    /// the preview window with the slot's printer and copies selected.
    /// </summary>
    public async Task PrintAsync(RenderedDocumentDto document, string slot, string title)
    {
        ArgumentNullException.ThrowIfNull(document);
        var setting = await ResolveAsync(slot).ConfigureAwait(true);
        string? error = null;
        if (setting is { Silent: true, Kind: not PrintTargetKind.Default, PrinterName: { } printer })
        {
            error = await SendAsync(document, title, setting.Kind, printer, setting.Copies).ConfigureAwait(true);
            if (error is null)
            {
                return;
            }
        }

        PdfPreviewWindow.Show(document, title, setting, error);
    }

    /// <summary>For "print after save": prints only when the slot has auto-print switched on.</summary>
    public async Task<bool> AutoPrintAsync(RenderedDocumentDto document, string slot, string title)
    {
        var setting = await ResolveAsync(slot).ConfigureAwait(true);
        if (setting is not { AutoPrint: true })
        {
            return false;
        }

        await PrintAsync(document, slot, title).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// Opens the cash drawer wired to the receipt printer (ESC/POS pulse). Works when the POS receipt slot
    /// is a printer installed on this PC. Returns null on success or an error text.
    /// </summary>
    public async Task<string?> OpenDrawerAsync()
    {
        var t = LocalizationManager.Instance;
        var setting = await ResolveAsync(PrintSlots.PosReceipt).ConfigureAwait(true);
        if (setting is not { Kind: PrintTargetKind.ThisPc, PrinterName: { } printer })
        {
            return t["Print_DrawerNeedsLocal"];
        }

        var error = await Task.Run(() => RawPrinter.Send(printer, RawPrinter.DrawerPulse, "ERP SAAS CASHIER APP drawer")).ConfigureAwait(true);
        return error is null ? null : string.Format(t.Culture, t["Print_Failed"], error);
    }

    /// <summary>Prints without any window. Returns null on success or an error text.</summary>
    public async Task<string?> SendAsync(RenderedDocumentDto document, string title, PrintTargetKind kind, string printerName, int copies)
    {
        ArgumentNullException.ThrowIfNull(document);
        var t = LocalizationManager.Instance;
        copies = Math.Clamp(copies, 1, 10);
        if (kind == PrintTargetKind.Server)
        {
            try
            {
                var result = await api.SendJsonAsync<ServerPrintResult>(HttpMethod.Post, PrinterApi.Print,
                    new ServerPrintRequest(printerName, title, document.PagesPngBase64, document.RasterDpi, copies)).ConfigureAwait(true);
                return result is { Success: true } ? null : string.Format(t.Culture, t["Print_Failed"], result?.ErrorMessage ?? t["Common_Error"]);
            }
            catch (HttpRequestException)
            {
                return t["Server_Unreachable"];
            }
        }

        return PrintLocal(DecodePages(document), title, printerName, copies);
    }

    public static List<PrintPage> DecodePages(RenderedDocumentDto document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var pages = new List<PrintPage>();
        foreach (var base64 in document.PagesPngBase64)
        {
            var image = new BitmapImage();
            using var stream = new MemoryStream(Convert.FromBase64String(base64));
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();

            // Physical page size: pixels / dpi → inches → WPF units (96 per inch).
            pages.Add(new PrintPage(image, image.PixelWidth * 96.0 / document.RasterDpi, image.PixelHeight * 96.0 / document.RasterDpi));
        }

        return pages;
    }

    /// <summary>
    /// Prints page images at real size on a printer of this PC. With no printer name the Windows
    /// dialog asks (returns null when cancelled too).
    /// </summary>
    public static string? PrintLocal(IReadOnlyList<PrintPage> pages, string title, string? printerName, int copies)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var t = LocalizationManager.Instance;
        var dialog = new PrintDialog();
        try
        {
            if (printerName is null)
            {
                if (dialog.ShowDialog() != true)
                {
                    return null;
                }
            }
            else
            {
                using var server = new LocalPrintServer();
                var queue = server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections])
                    .FirstOrDefault(q => string.Equals(q.FullName, printerName, StringComparison.OrdinalIgnoreCase));
                if (queue is null)
                {
                    return string.Format(t.Culture, t["Print_Failed"], string.Format(t.Culture, t["Print_NotInstalled"], printerName));
                }

                dialog.PrintQueue = queue;
                dialog.PrintTicket = queue.DefaultPrintTicket;
                dialog.PrintTicket.CopyCount = copies;
                if (pages.Count > 0 && pages[0].WidthDip * 25.4 / 96 <= 100)
                {
                    // Receipt roll: paper as long as the receipt.
                    dialog.PrintTicket.PageMediaSize = new PageMediaSize(pages[0].WidthDip, pages[0].HeightDip);
                }
            }

            dialog.PrintDocument(BuildDocument(pages).DocumentPaginator, title);
            return null;
        }
        catch (PrintSystemException ex)
        {
            return string.Format(t.Culture, t["Print_Failed"], ex.Message);
        }
    }

    /// <summary>One fixed page per document page, at the real size (A4 or 80 mm roll).</summary>
    public static FixedDocument BuildDocument(IReadOnlyList<PrintPage> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var document = new FixedDocument();
        foreach (var p in pages)
        {
            var page = new FixedPage { Width = p.WidthDip, Height = p.HeightDip };
            page.Children.Add(new System.Windows.Controls.Image { Source = p.Image, Width = p.WidthDip, Height = p.HeightDip, Stretch = Stretch.Fill });
            var content = new PageContent();
            ((System.Windows.Markup.IAddChild)content).AddChild(page);
            document.Pages.Add(content);
        }

        return document;
    }
}
