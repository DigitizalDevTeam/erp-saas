using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Settings.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Controls;

namespace ErpPos.Desktop.Printing;

/// <summary>
/// Preview of a document rendered by the Hub, with Print and Save PDF (PRINT-DOCUMENTS). The Hub
/// sends the PDF plus a 300 dpi image per page, so the PCs need no PDF engine and every PC prints
/// exactly the same. The printer list holds the Windows dialog, this PC's printers and the
/// printers the server PC shares; the PC's setting for the document picks the first choice.
/// </summary>
public partial class PdfPreviewWindow : FluentWindow
{
    public PdfPreviewWindow() => InitializeComponent();

    /// <param name="setting">This PC's printer setting for the document (preselects printer and copies).</param>
    /// <param name="status">Message to show at once, e.g. why a silent print failed.</param>
    public static void Show(RenderedDocumentDto document, string title, DevicePrinterDto? setting = null, string? status = null)
    {
        var window = new PdfPreviewWindow
        {
            DataContext = new PdfPreviewViewModel(document, title, setting, status),
            Owner = Application.Current.MainWindow,
        };
        window.ShowDialog();
    }
}

public sealed partial class PdfPreviewViewModel : ObservableObject
{
    private readonly RenderedDocumentDto _document;
    private readonly List<PrintPage> _pages;
    private readonly DocumentPrinter? _printer = App.Services?.GetService<DocumentPrinter>();

    public PdfPreviewViewModel(RenderedDocumentDto document, string title, DevicePrinterDto? setting = null, string? status = null)
    {
        _document = document;
        Title = title;
        Status = status;
        _pages = DocumentPrinter.DecodePages(document);
        foreach (var page in _pages)
        {
            Pages.Add(page.Image);
        }

        Copies = setting?.Copies ?? 1;
        _ = LoadTargetsAsync(setting);
    }

    public string Title { get; }

    public ObservableCollection<BitmapSource> Pages { get; } = [];

    /// <summary>Windows dialog first, then this PC's printers, then the server's shared printers.</summary>
    public ObservableCollection<PrintTarget> Targets { get; } = [PrintTarget.Choose()];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirectTarget))]
    public partial PrintTarget? SelectedTarget { get; set; }

    [ObservableProperty]
    public partial double Copies { get; set; } = 1;

    /// <summary>Copies are set here only for a chosen printer; the Windows dialog has its own.</summary>
    public bool IsDirectTarget => SelectedTarget is { Kind: not PrintTargetKind.Default };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageWidth))]
    public partial double ZoomPercent { get; set; } = 100;

    [ObservableProperty]
    public partial string? Status { get; set; }

    /// <summary>Displayed page width at the current zoom (real size at 100 %).</summary>
    public double PageWidth => (_pages.Count == 0 ? 600 : _pages[0].WidthDip) * ZoomPercent / 100;

    private async Task LoadTargetsAsync(DevicePrinterDto? setting)
    {
        SelectedTarget = Targets[0];
        if (_printer is null)
        {
            return;
        }

        var targets = await _printer.GetTargetsAsync().ConfigureAwait(true);
        Targets.Clear();
        foreach (var target in targets)
        {
            Targets.Add(target);
        }

        SelectedTarget = (setting is null ? null : Targets.FirstOrDefault(t => t.Matches(setting.Kind, setting.PrinterName))) ?? Targets[0];
    }

    [RelayCommand]
    private void ZoomIn() => ZoomPercent = Math.Min(300, ZoomPercent + 25);

    [RelayCommand]
    private void ZoomOut() => ZoomPercent = Math.Max(25, ZoomPercent - 25);

    [RelayCommand]
    private async Task PrintAsync()
    {
        var t = LocalizationManager.Instance;
        var target = SelectedTarget ?? PrintTarget.Choose();
        if (target.Kind == PrintTargetKind.Default || target.PrinterName is null)
        {
            var dialogError = DocumentPrinter.PrintLocal(_pages, Title, null, 1);
            Status = dialogError ?? t["Print_Sent"];
            return;
        }

        Status = t["Print_Sending"];
        var copies = (int)Math.Clamp(Copies, 1, 10);
        var error = _printer is null
            ? DocumentPrinter.PrintLocal(_pages, Title, target.PrinterName, copies)
            : await _printer.SendAsync(_document, Title, target.Kind, target.PrinterName, copies).ConfigureAwait(true);
        Status = error ?? string.Format(t.Culture, t[target.Kind == PrintTargetKind.Server ? "Print_SentServer" : "Print_SentTo"], target.PlainName ?? target.Label);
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
