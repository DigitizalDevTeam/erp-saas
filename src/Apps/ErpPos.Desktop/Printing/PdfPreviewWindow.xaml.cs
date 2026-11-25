using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Settings.Contracts;
using Wpf.Ui.Controls;

namespace ErpPos.Desktop.Printing;

/// <summary>
/// Preview of a document rendered by the Hub, with Print and Save PDF (PRINT-DOCUMENTS). The Hub
/// sends the PDF plus a 300 dpi image per page, so the PCs need no PDF engine and every PC prints
/// exactly the same. Printing uses normal Windows printing; 80 mm receipt printers work through their driver.
/// </summary>
public partial class PdfPreviewWindow : FluentWindow
{
    public PdfPreviewWindow() => InitializeComponent();

    public static void Show(RenderedDocumentDto document, string title)
    {
        var window = new PdfPreviewWindow
        {
            DataContext = new PdfPreviewViewModel(document, title),
            Owner = Application.Current.MainWindow,
        };
        window.ShowDialog();
    }
}

public sealed partial class PdfPreviewViewModel : ObservableObject
{
    private readonly RenderedDocumentDto _document;
    private readonly List<(BitmapSource Image, double WidthDip, double HeightDip)> _pages = [];

    public PdfPreviewViewModel(RenderedDocumentDto document, string title)
    {
        _document = document;
        Title = title;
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
            var widthDip = image.PixelWidth * 96.0 / document.RasterDpi;
            var heightDip = image.PixelHeight * 96.0 / document.RasterDpi;
            _pages.Add((image, widthDip, heightDip));
            Pages.Add(image);
        }

        _ = LoadTargetsAsync();
    }

    public string Title { get; }

    public ObservableCollection<BitmapSource> Pages { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageWidth))]
    public partial double ZoomPercent { get; set; } = 100;

    [ObservableProperty]
    public partial string? Status { get; set; }

    /// <summary>Displayed page width at the current zoom (real size at 100 %).</summary>
    public double PageWidth => (_pages.Count == 0 ? 600 : _pages[0].WidthDip) * ZoomPercent / 100;

    [RelayCommand]
    private void ZoomIn() => ZoomPercent = Math.Min(300, ZoomPercent + 25);

    [RelayCommand]
    private void ZoomOut() => ZoomPercent = Math.Max(25, ZoomPercent - 25);

    /// <summary>"This PC" first, then the printers the server PC shares on the LAN.</summary>
    public ObservableCollection<PrintTarget> Targets { get; } = [PrintTarget.ThisPc()];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsServerTarget))]
    public partial PrintTarget? SelectedTarget { get; set; }

    [ObservableProperty]
    public partial double Copies { get; set; } = 1;

    public bool IsServerTarget => SelectedTarget?.ServerPrinter is not null;

    /// <summary>Receipts and A4 documents remember their own last printer (for this session).</summary>
    private bool IsRoll => _pages.Count > 0 && _pages[0].WidthDip * 25.4 / 96 <= 100;

    private static readonly Dictionary<bool, string?> LastServerPrinter = [];

    private async Task LoadTargetsAsync()
    {
        SelectedTarget = Targets[0];
        if (App.Services?.GetService(typeof(Services.IdentityApi)) is not Services.IdentityApi api)
        {
            return;
        }

        try
        {
            var shared = await api.GetAsync<List<ServerPrinterDto>>(PrinterApi.SharedPrinters).ConfigureAwait(true) ?? [];
            foreach (var p in shared)
            {
                Targets.Add(new PrintTarget(string.Format(LocalizationManager.Instance.Culture, LocalizationManager.Instance["Print_OnServer"], p.Label), p.PrinterName, p.Label));
            }

            if (LastServerPrinter.TryGetValue(IsRoll, out var last) && Targets.FirstOrDefault(t => t.ServerPrinter == last) is { } remembered)
            {
                SelectedTarget = remembered;
            }
        }
        catch (HttpRequestException)
        {
            // Server unreachable: printing on this PC still works.
        }
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        LastServerPrinter[IsRoll] = SelectedTarget?.ServerPrinter;
        if (SelectedTarget?.ServerPrinter is { } serverPrinter)
        {
            await PrintOnServerAsync(serverPrinter, SelectedTarget.PrinterLabel ?? SelectedTarget.Label).ConfigureAwait(true);
            return;
        }

        PrintOnThisPc();
    }

    private async Task PrintOnServerAsync(string printerName, string label)
    {
        var t = LocalizationManager.Instance;
        if (App.Services?.GetService(typeof(Services.IdentityApi)) is not Services.IdentityApi api)
        {
            return;
        }

        Status = t["Print_Sending"];
        try
        {
            var request = new ServerPrintRequest(printerName, Title, _document.PagesPngBase64, _document.RasterDpi, (int)Math.Clamp(Copies, 1, 10));
            var result = await api.SendJsonAsync<ServerPrintResult>(HttpMethod.Post, PrinterApi.Print, request).ConfigureAwait(true);
            Status = result is { Success: true }
                ? string.Format(t.Culture, t["Print_SentServer"], label)
                : string.Format(t.Culture, t["Print_Failed"], result?.ErrorMessage ?? t["Common_Error"]);
        }
        catch (HttpRequestException)
        {
            Status = t["Server_Unreachable"];
        }
    }

    private void PrintOnThisPc()
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        // One fixed page per document page, at the real size (A4 or 80 mm roll).
        var document = new FixedDocument();
        foreach (var (image, widthDip, heightDip) in _pages)
        {
            var page = new FixedPage { Width = widthDip, Height = heightDip };
            page.Children.Add(new System.Windows.Controls.Image { Source = image, Width = widthDip, Height = heightDip, Stretch = Stretch.Fill });
            var content = new PageContent();
            ((System.Windows.Markup.IAddChild)content).AddChild(page);
            document.Pages.Add(content);
        }

        dialog.PrintDocument(document.DocumentPaginator, Title);
        Status = LocalizationManager.Instance["Print_Sent"];
    }

    [RelayCommand]
    private void SavePdf()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = _document.FileName, Filter = "PDF|*.pdf", DefaultExt = ".pdf" };
        if (dialog.ShowDialog() == true)
        {
            File.WriteAllBytes(dialog.FileName, Convert.FromBase64String(_document.PdfBase64));
            Status = LocalizationManager.Instance["Print_Saved"];
        }
    }
}

/// <summary>Where to print: this PC (<see cref="ServerPrinter"/> null) or a printer shared by the server PC (<see cref="PrinterLabel"/> = its plain name).</summary>
public sealed record PrintTarget(string Label, string? ServerPrinter, string? PrinterLabel = null)
{
    public static PrintTarget ThisPc() => new(LocalizationManager.Instance["Print_ThisPc"], null);

    /// <summary>What screen readers and UI Automation announce for the list item.</summary>
    public override string ToString() => Label;
}
