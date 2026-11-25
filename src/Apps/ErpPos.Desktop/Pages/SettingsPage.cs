using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Desktop.Shell;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Pages;

/// <summary>
/// Settings (admin): Company & branding, Branches, Taxes, Numbering. One branding for every
/// printed document (PRINT-DOCUMENTS) — no per-document templates, colours or logos.
/// </summary>
public sealed partial class SettingsViewModel(IdentityApi api) : ObservableObject, IPageActivated
{
    public IReadOnlyList<AppLanguage> Languages { get; } = LocalizationManager.Supported;

    public IReadOnlyList<TimeZoneInfo> TimeZones { get; } = TimeZoneInfo.GetSystemTimeZones();

    public ObservableCollection<BranchDto> Branches { get; } = [];

    public ObservableCollection<TaxDto> Taxes { get; } = [];

    public ObservableCollection<NumberingRow> Numbering { get; } = [];

    // ---- company form (editable copy of CompanyDto)
    [ObservableProperty]
    public partial string CompanyName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? TaxNumber { get; set; }

    [ObservableProperty]
    public partial string? Address { get; set; }

    [ObservableProperty]
    public partial string? Phone { get; set; }

    [ObservableProperty]
    public partial string? Email { get; set; }

    [ObservableProperty]
    public partial string? Website { get; set; }

    [ObservableProperty]
    public partial string Currency { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? DocumentFooter { get; set; }

    [ObservableProperty]
    public partial string AccentColor { get; set; } = "#1F4E79";

    [ObservableProperty]
    public partial AppLanguage? DocumentLanguage { get; set; }

    [ObservableProperty]
    public partial BitmapImage? Logo { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; set; }

    // ---- branch form
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBranchFormOpen))]
    public partial BranchDto? SelectedBranch { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBranchFormOpen))]
    public partial bool NewBranch { get; set; }

    public bool IsBranchFormOpen => SelectedBranch is not null || NewBranch;

    [ObservableProperty]
    public partial string BranchCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BranchName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? BranchAddress { get; set; }

    [ObservableProperty]
    public partial TimeZoneInfo? BranchTimeZone { get; set; }

    [ObservableProperty]
    public partial bool BranchRetail { get; set; } = true;

    [ObservableProperty]
    public partial bool BranchRestaurant { get; set; }

    [ObservableProperty]
    public partial bool BranchActive { get; set; } = true;

    // ---- tax form
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTaxFormOpen))]
    public partial TaxDto? SelectedTax { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTaxFormOpen))]
    public partial bool NewTax { get; set; }

    public bool IsTaxFormOpen => SelectedTax is not null || NewTax;

    [ObservableProperty]
    public partial string TaxCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TaxName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial decimal TaxRate { get; set; }

    [ObservableProperty]
    public partial int TaxKind { get; set; } = 2;

    [ObservableProperty]
    public partial bool TaxActive { get; set; } = true;

    public void OnActivated() => LoadCommand.Execute(null);

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            if (await api.GetAsync<CompanyDto>(SettingsApi.Company).ConfigureAwait(true) is { } c)
            {
                (CompanyName, TaxNumber, Address, Phone, Email, Website) = (c.Name, c.TaxNumber, c.Address, c.Phone, c.Email, c.Website);
                (Currency, DocumentFooter, AccentColor) = (c.BaseCurrency, c.DocumentFooter, c.AccentColor);
                DocumentLanguage = Languages.FirstOrDefault(l => l.Code == c.DocumentLanguage);
            }
            await LoadLogoAsync().ConfigureAwait(true);

            Branches.Clear();
            (await api.GetAsync<List<BranchDto>>(SettingsApi.AllBranches).ConfigureAwait(true) ?? []).ForEach(Branches.Add);
            Taxes.Clear();
            (await api.GetAsync<List<TaxDto>>(SettingsApi.Taxes).ConfigureAwait(true) ?? []).ForEach(Taxes.Add);
            Numbering.Clear();
            foreach (var n in await api.GetAsync<List<NumberingDto>>(SettingsApi.Numbering).ConfigureAwait(true) ?? [])
            {
                Numbering.Add(new NumberingRow(n));
            }

            await LoadPrintersAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    // ---- company ----------------------------------------------------------------------------

    [RelayCommand]
    private async Task SaveCompanyAsync()
    {
        var dto = new CompanyDto(CompanyName, TaxNumber, Address, Phone, Email, Website, Currency,
            DocumentLanguage?.Code ?? "pt", DocumentFooter, AccentColor, Logo is not null);
        await RunAsync(api.SendJsonAsync<SettingsResult>(HttpMethod.Put, SettingsApi.Company, dto)).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ChooseLogoAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "PNG / JPEG|*.png;*.jpg;*.jpeg",
            Title = LocalizationManager.Instance["Settings_Logo"],
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var bytes = await File.ReadAllBytesAsync(dialog.FileName).ConfigureAwait(true);
        var ok = await RunAsync(api.SendJsonAsync<SettingsResult>(
            HttpMethod.Put, SettingsApi.CompanyLogo, new LogoUpload(Path.GetFileName(dialog.FileName), Convert.ToBase64String(bytes)))).ConfigureAwait(true);
        if (ok)
        {
            await LoadLogoAsync().ConfigureAwait(true);
        }
    }

    private async Task LoadLogoAsync()
    {
        var bytes = await api.GetBytesAsync(SettingsApi.CompanyLogo).ConfigureAwait(true);
        if (bytes is null)
        {
            Logo = null;
            return;
        }

        var image = new BitmapImage();
        using var stream = new MemoryStream(bytes);
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        Logo = image;
    }

    /// <summary>Sample A4 invoice / 80 mm receipt with the saved branding (check look + test printer).</summary>
    [RelayCommand]
    private async Task PreviewAsync(string format)
    {
        try
        {
            var document = await api.GetAsync<RenderedDocumentDto>(
                SettingsApi.SampleDocument.Replace("{format}", format, StringComparison.Ordinal)).ConfigureAwait(true);
            if (document is null)
            {
                Show(LocalizationManager.Instance["Common_Error"], error: true);
                return;
            }

            Printing.PdfPreviewWindow.Show(document, LocalizationManager.Instance[format == "roll80" ? "Settings_PreviewReceipt" : "Settings_PreviewA4"]);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    // ---- branches ---------------------------------------------------------------------------

    partial void OnSelectedBranchChanged(BranchDto? value)
    {
        if (value is null)
        {
            return;
        }

        NewBranch = false;
        BranchCode = value.Code;
        BranchName = value.Name;
        BranchAddress = value.Address;
        BranchTimeZone = TimeZones.FirstOrDefault(z => z.Id == value.TimeZoneId);
        BranchRetail = value.IsRetail;
        BranchRestaurant = value.IsRestaurant;
        BranchActive = value.IsActive;
    }

    [RelayCommand]
    private void AddBranch()
    {
        SelectedBranch = null;
        NewBranch = true;
        BranchCode = $"B{Branches.Count + 1:00}";
        BranchName = string.Empty;
        BranchAddress = null;
        BranchTimeZone = TimeZoneInfo.Local;
        BranchRetail = true;
        BranchRestaurant = false;
        BranchActive = true;
    }

    [RelayCommand]
    private async Task SaveBranchAsync()
    {
        var request = new SaveBranchRequest(BranchCode, BranchName, BranchAddress, BranchTimeZone?.Id ?? TimeZoneInfo.Local.Id,
            BranchRetail, BranchRestaurant, BranchActive);
        var route = NewBranch || SelectedBranch is null ? SettingsApi.AllBranches : $"{SettingsApi.AllBranches}/{SelectedBranch.Id}";
        var method = NewBranch || SelectedBranch is null ? HttpMethod.Post : HttpMethod.Put;
        if (await RunAsync(api.SendJsonAsync<SettingsResult>(method, route, request)).ConfigureAwait(true))
        {
            NewBranch = false;
            await LoadAsync().ConfigureAwait(true);
        }
    }

    // ---- taxes ------------------------------------------------------------------------------

    partial void OnSelectedTaxChanged(TaxDto? value)
    {
        if (value is null)
        {
            return;
        }

        NewTax = false;
        TaxCode = value.Code;
        TaxName = value.Name;
        TaxRate = value.RatePercent;
        TaxKind = value.Kind;
        TaxActive = value.IsActive;
    }

    [RelayCommand]
    private void AddTax()
    {
        SelectedTax = null;
        NewTax = true;
        TaxCode = string.Empty;
        TaxName = string.Empty;
        TaxRate = 0;
        TaxKind = 2;
        TaxActive = true;
    }

    [RelayCommand]
    private async Task SaveTaxAsync()
    {
        var request = new SaveTaxRequest(TaxCode, TaxName, TaxRate, TaxKind, TaxActive);
        var route = NewTax || SelectedTax is null ? SettingsApi.Taxes : $"{SettingsApi.Taxes}/{SelectedTax.Id}";
        var method = NewTax || SelectedTax is null ? HttpMethod.Post : HttpMethod.Put;
        if (await RunAsync(api.SendJsonAsync<SettingsResult>(method, route, request)).ConfigureAwait(true))
        {
            NewTax = false;
            await LoadAsync().ConfigureAwait(true);
        }
    }

    // ---- numbering --------------------------------------------------------------------------

    [RelayCommand]
    private async Task SaveNumberingAsync(NumberingRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (await RunAsync(api.SendJsonAsync<SettingsResult>(
                HttpMethod.Put, SettingsApi.Numbering, new SaveNumberingRequest(row.DocumentType, row.Prefix, row.Padding))).ConfigureAwait(true))
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    // ---- printers on the server PC ----------------------------------------------------------

    public ObservableCollection<PrinterRow> Printers { get; } = [];

    [ObservableProperty]
    public partial bool HasNoPrinters { get; set; }

    [RelayCommand]
    private async Task LoadPrintersAsync()
    {
        try
        {
            Printers.Clear();
            foreach (var p in await api.GetAsync<List<ServerPrinterDto>>(PrinterApi.ServerPrinters).ConfigureAwait(true) ?? [])
            {
                Printers.Add(new PrinterRow(p));
            }

            HasNoPrinters = Printers.Count == 0;
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task SavePrinterAsync(PrinterRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (await RunAsync(api.SendJsonAsync<SettingsResult>(
                HttpMethod.Put, PrinterApi.ServerPrinters, new SaveSharedPrinterRequest(row.PrinterName, row.Label, row.IsShared))).ConfigureAwait(true))
        {
            await LoadPrintersAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private Task TestA4Async(PrinterRow? row) => TestPrintAsync(row, "a4");

    [RelayCommand]
    private Task Test80Async(PrinterRow? row) => TestPrintAsync(row, "roll80");

    /// <summary>Prints the sample document straight on the server printer (no preview).</summary>
    private async Task TestPrintAsync(PrinterRow? row, string format)
    {
        if (row is null)
        {
            return;
        }

        var t = LocalizationManager.Instance;
        try
        {
            var document = await api.GetAsync<RenderedDocumentDto>(
                SettingsApi.SampleDocument.Replace("{format}", format, StringComparison.Ordinal)).ConfigureAwait(true);
            if (document is null)
            {
                Show(t["Common_Error"], error: true);
                return;
            }

            var result = await api.SendJsonAsync<ServerPrintResult>(HttpMethod.Post, PrinterApi.TestPrint,
                new ServerPrintRequest(row.PrinterName, "ERPPOS test", document.PagesPngBase64, document.RasterDpi, 1)).ConfigureAwait(true);
            if (result is { Success: true })
            {
                Show(string.Format(t.Culture, t["Print_SentServer"], row.Label), error: false);
            }
            else
            {
                Show(string.Format(t.Culture, t["Print_Failed"], result?.ErrorMessage ?? t["Common_Error"]), error: true);
            }
        }
        catch (HttpRequestException)
        {
            Show(t["Server_Unreachable"], error: true);
        }
    }

    // ---- helpers ----------------------------------------------------------------------------

    private async Task<bool> RunAsync(Task<SettingsResult?> call)
    {
        var t = LocalizationManager.Instance;
        try
        {
            var result = await call.ConfigureAwait(true);
            if (result is { Success: true })
            {
                Show(t["Users_Saved"], error: false);
                return true;
            }

            var key = "Settings_Err_" + (result?.ErrorCode ?? "failed").Replace('.', '_');
            var text = t[key];
            Show(text.StartsWith('[') ? result?.ErrorMessage ?? t["Common_Error"] : text, error: true);
            return false;
        }
        catch (HttpRequestException)
        {
            Show(t["Server_Unreachable"], error: true);
            return false;
        }
    }

    private void Show(string text, bool error)
    {
        Message = text;
        MessageIsError = error;
    }
}

/// <summary>Editable numbering row.</summary>
public sealed partial class NumberingRow(NumberingDto dto) : ObservableObject
{
    public string DocumentType { get; } = dto.DocumentType;

    public string LabelKey => "Doc_" + DocumentType;

    public string ModuleKey => "DocModule_" + dto.Module;

    public string Example { get; } = dto.Example;

    [ObservableProperty]
    public partial string Prefix { get; set; } = dto.Prefix;

    [ObservableProperty]
    public partial int Padding { get; set; } = dto.Padding;
}

/// <summary>A printer on the server PC with its editable share setting.</summary>
public sealed partial class PrinterRow(ServerPrinterDto dto) : ObservableObject
{
    public string PrinterName { get; } = dto.PrinterName;

    public bool IsDefault { get; } = dto.IsDefault;

    public bool IsOffline { get; } = !dto.IsOnline;

    [ObservableProperty]
    public partial string Label { get; set; } = dto.Label;

    [ObservableProperty]
    public partial bool IsShared { get; set; } = dto.IsShared;
}

public partial class SettingsView
{
    public SettingsView() => InitializeComponent();
}
