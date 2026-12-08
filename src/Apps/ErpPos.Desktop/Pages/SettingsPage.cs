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

    public void OnActivated()
    {
        LoadCommand.Execute(null);
        LoadEmailCommand.Execute(null);
    }

    // ---- email (Hub outbox) --------------------------------------------------------------------

    public ObservableCollection<OutboxDto> Outbox { get; } = [];

    [ObservableProperty]
    public partial string? SmtpHost { get; set; }

    [ObservableProperty]
    public partial double SmtpPort { get; set; } = 587;

    [ObservableProperty]
    public partial bool SmtpSsl { get; set; } = true;

    [ObservableProperty]
    public partial string? SmtpUser { get; set; }

    /// <summary>Typed only to change it; left empty keeps the stored one.</summary>
    [ObservableProperty]
    public partial string? SmtpPassword { get; set; }

    [ObservableProperty]
    public partial string? SmtpPasswordHint { get; set; }

    [ObservableProperty]
    public partial string? EmailFrom { get; set; }

    [ObservableProperty]
    public partial string? EmailFromName { get; set; }

    [ObservableProperty]
    public partial bool EmailEnabled { get; set; }

    [ObservableProperty]
    public partial string? TestTo { get; set; }

    [RelayCommand]
    private async Task LoadEmailAsync()
    {
        try
        {
            var s = await api.GetAsync<EmailSettingsDto>(EmailApi.Settings).ConfigureAwait(true);
            if (s is not null)
            {
                (SmtpHost, SmtpPort, SmtpSsl, SmtpUser, EmailFrom, EmailFromName, EmailEnabled) = (s.Host, s.Port, s.UseSsl, s.UserName, s.FromAddress, s.FromName, s.IsEnabled);
                SmtpPasswordHint = LocalizationManager.Instance[s.HasPassword ? "Email_PasswordKept" : "Email_PasswordNone"];
            }

            Outbox.ReplaceAll(await api.GetAsync<List<OutboxDto>>(EmailApi.Outbox).ConfigureAwait(true) ?? []);
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
        }
    }

    [RelayCommand]
    private async Task SaveEmailAsync()
    {
        var body = new SaveEmailSettingsRequest(SmtpHost, (int)SmtpPort, SmtpSsl, SmtpUser, string.IsNullOrEmpty(SmtpPassword) ? null : SmtpPassword, EmailFrom, EmailFromName,
            EmailEnabled);
        if (await SendEmailAsync(HttpMethod.Put, EmailApi.Settings, body).ConfigureAwait(true))
        {
            SmtpPassword = null;
            await LoadEmailAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task TestEmailAsync()
    {
        if (await SendEmailAsync(HttpMethod.Post, EmailApi.Test, new SendTestEmailRequest(TestTo ?? string.Empty)).ConfigureAwait(true))
        {
            Show(LocalizationManager.Instance["Email_TestSent"], error: false);
        }

        await LoadEmailAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task RetryEmailAsync(OutboxDto? message)
    {
        if (message is not null && await SendEmailAsync(HttpMethod.Post, EmailApi.Retry(message.Id), new { }).ConfigureAwait(true))
        {
            await LoadEmailAsync().ConfigureAwait(true);
        }
    }

    private async Task<bool> SendEmailAsync(HttpMethod method, string route, object body)
    {
        try
        {
            var r = await api.SendJsonAsync<EmailResult>(method, route, body).ConfigureAwait(true);
            if (r is not { Success: true })
            {
                var key = LocalizationManager.Instance["EmailErr_" + (r?.ErrorCode ?? "failed").Replace('.', '_')];
                Show(key.StartsWith('[') ? r?.ErrorMessage ?? LocalizationManager.Instance["Common_Error"] : $"{key} {r?.ErrorMessage}", error: true);
                return false;
            }

            Show(LocalizationManager.Instance["Users_Saved"], error: false);
            return true;
        }
        catch (HttpRequestException)
        {
            Show(LocalizationManager.Instance["Server_Unreachable"], error: true);
            return false;
        }
    }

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
            await LoadSlotsAsync().ConfigureAwait(true);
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

            var setting = App.Services?.GetService(typeof(Printing.DocumentPrinter)) is Printing.DocumentPrinter printer
                ? await printer.ResolveAsync(format == "roll80" ? PrintSlots.RollDefault : PrintSlots.A4Default).ConfigureAwait(true)
                : null;
            Printing.PdfPreviewWindow.Show(document, LocalizationManager.Instance[format == "roll80" ? "Settings_PreviewReceipt" : "Settings_PreviewA4"], setting);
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
                new ServerPrintRequest(row.PrinterName, "ERP SAAS CASHIER APP test", document.PagesPngBase64, document.RasterDpi, 1)).ConfigureAwait(true);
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

    // ---- printers for this PC (per print slot) ---------------------------------------------

    public ObservableCollection<SlotRow> Slots { get; } = [];

    [RelayCommand]
    private async Task LoadSlotsAsync()
    {
        var printer = App.Services?.GetService(typeof(Printing.DocumentPrinter)) as Printing.DocumentPrinter;
        if (printer is null)
        {
            return;
        }

        var targets = await printer.GetTargetsAsync().ConfigureAwait(true);
        var settings = await printer.GetSettingsAsync(refresh: true).ConfigureAwait(true);
        Slots.Clear();
        foreach (var s in settings)
        {
            Slots.Add(new SlotRow(s, targets));
        }
    }

    [RelayCommand]
    private async Task SaveSlotAsync(SlotRow? row)
    {
        if (row is null)
        {
            return;
        }

        var target = row.SelectedTarget ?? row.Targets[0];
        var dto = new DevicePrinterDto(row.Slot, target.Kind, target.PrinterName, row.Silent, (int)row.Copies, row.AutoPrint);
        if (await RunAsync(api.SendJsonAsync<SettingsResult>(HttpMethod.Put, DevicePrinterApi.ThisPc, dto)).ConfigureAwait(true))
        {
            (App.Services?.GetService(typeof(Printing.DocumentPrinter)) as Printing.DocumentPrinter)?.Invalidate();
            row.Silent = row.Silent && target.Kind != PrintTargetKind.Default;
        }
    }

    /// <summary>Prints the sample of the slot's paper exactly as a real document of that group would.</summary>
    [RelayCommand]
    private async Task TestSlotAsync(SlotRow? row)
    {
        if (row is null || App.Services?.GetService(typeof(Printing.DocumentPrinter)) is not Printing.DocumentPrinter printer)
        {
            return;
        }

        var t = LocalizationManager.Instance;
        try
        {
            var document = await api.GetAsync<RenderedDocumentDto>(
                SettingsApi.SampleDocument.Replace("{format}", PrintSlots.FormatOf(row.Slot), StringComparison.Ordinal)).ConfigureAwait(true);
            if (document is not null)
            {
                await printer.PrintAsync(document, row.Slot, t["Slot_" + row.Slot]).ConfigureAwait(true);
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

/// <summary>One print slot of this PC: where it prints, copies, silent, print after saving.</summary>
public sealed partial class SlotRow : ObservableObject
{
    public SlotRow(DevicePrinterDto dto, IReadOnlyList<Printing.PrintTarget> targets)
    {
        Slot = dto.Slot;
        var t = LocalizationManager.Instance;
        var first = new Printing.PrintTarget(t[PrintSlots.IsDefault(dto.Slot) ? "Printers_AskEachTime" : "Printers_SameAsDefault"], PrintTargetKind.Default, null);
        Targets = [first, .. targets.Where(x => x.Kind != PrintTargetKind.Default)];
        SelectedTarget = Targets.FirstOrDefault(x => x.Matches(dto.Kind, dto.PrinterName)) ?? first;
        Copies = dto.Copies;
        Silent = dto.Silent;
        AutoPrint = dto.AutoPrint;
    }

    public string Slot { get; }

    public string LabelKey => "Slot_" + Slot;

    public bool IsDefaultSlot => PrintSlots.IsDefault(Slot);

    public IReadOnlyList<Printing.PrintTarget> Targets { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrinter))]
    public partial Printing.PrintTarget? SelectedTarget { get; set; }

    /// <summary>Copies and silent only make sense with a chosen printer.</summary>
    public bool HasPrinter => SelectedTarget is { Kind: not PrintTargetKind.Default };

    [ObservableProperty]
    public partial double Copies { get; set; }

    [ObservableProperty]
    public partial bool Silent { get; set; }

    [ObservableProperty]
    public partial bool AutoPrint { get; set; }
}

public partial class SettingsView
{
    public SettingsView() => InitializeComponent();
}
