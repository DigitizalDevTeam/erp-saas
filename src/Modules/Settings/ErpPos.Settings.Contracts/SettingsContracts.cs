namespace ErpPos.Settings.Contracts;

public static class SettingsApi
{
    public const string Company = "/api/v1/settings/company";
    public const string CompanyLogo = "/api/v1/settings/company/logo";
    public const string AllBranches = "/api/v1/settings/branches";
    public const string Taxes = "/api/v1/settings/taxes";
    public const string Numbering = "/api/v1/settings/numbering";

    /// <summary>Sample document for checking branding and printers: {format} = a4 | roll80.</summary>
    public const string SampleDocument = "/api/v1/documents/sample/{format}";
}

public static class PrinterApi
{
    /// <summary>Admin: all printers on the server PC with their share setting.</summary>
    public const string ServerPrinters = "/api/v1/printers/server";

    /// <summary>Any PC: only the printers shared on the network.</summary>
    public const string SharedPrinters = "/api/v1/printers/shared";

    public const string Print = "/api/v1/printers/server/print";

    /// <summary>Admin: test page on any installed printer, shared or not.</summary>
    public const string TestPrint = "/api/v1/printers/server/test";
}

/// <summary>A printer installed on the server PC.</summary>
public sealed record ServerPrinterDto(string PrinterName, string Label, bool IsShared, bool IsDefault, bool IsOnline);

public sealed record SaveSharedPrinterRequest(string PrinterName, string Label, bool IsShared);

/// <summary>Print rendered pages on a shared server printer.</summary>
/// <param name="PagesPngBase64">Page images at <paramref name="RasterDpi"/> (from the document engine).</param>
public sealed record ServerPrintRequest(string PrinterName, string Title, IReadOnlyList<string> PagesPngBase64, int RasterDpi, int Copies);

public sealed record ServerPrintResult(bool Success, string? ErrorCode, string? ErrorMessage);

/// <summary>A rendered document sent to a PC: PDF + one PNG per page (base64), and the raster DPI.</summary>
public sealed record RenderedDocumentDto(string FileName, string PdfBase64, IReadOnlyList<string> PagesPngBase64, int RasterDpi);

public sealed record CompanyDto(
    string Name,
    string? TaxNumber,
    string? Address,
    string? Phone,
    string? Email,
    string? Website,
    string BaseCurrency,
    string DocumentLanguage,
    string? DocumentFooter,
    string AccentColor,
    bool HasLogo);

/// <summary>Logo upload: PNG or JPEG, base64, max 1 MB.</summary>
public sealed record LogoUpload(string FileName, string Base64);

public sealed record BranchDto(
    Guid Id, string Code, string Name, string? Address, string TimeZoneId, bool IsRetail, bool IsRestaurant, bool IsActive);

public sealed record SaveBranchRequest(
    string Code, string Name, string? Address, string TimeZoneId, bool IsRetail, bool IsRestaurant, bool IsActive);

/// <param name="Kind">0 sales, 1 purchases, 2 both.</param>
public sealed record TaxDto(Guid Id, string Code, string Name, decimal RatePercent, int Kind, bool IsActive);

public sealed record SaveTaxRequest(string Code, string Name, decimal RatePercent, int Kind, bool IsActive);

/// <summary>A numbering template row in Settings → Numbering, with an example of the next number.</summary>
public sealed record NumberingDto(string DocumentType, string Module, string Prefix, int Padding, string Example);

public sealed record SaveNumberingRequest(string DocumentType, string Prefix, int Padding);

public sealed record SettingsResult(bool Success, string? ErrorCode, string? ErrorMessage, Guid? Id = null)
{
    public static SettingsResult Ok(Guid? id = null) => new(true, null, null, id);

    public static SettingsResult Fail(string code, string message) => new(false, code, message);
}

/// <summary>
/// Document numbers for every module (PLAN §3.4). Call inside the posting transaction; the number
/// is taken under a row lock, so it is unique and gap-free within the series.
/// </summary>
public interface IDocumentNumbering
{
    /// <param name="documentType">e.g. "invoice", "pos_cash_sale".</param>
    /// <param name="businessDate">Picks the fiscal year (calendar year for now).</param>
    /// <param name="tillId">POS till for till series (offline-capable POS documents); null for back office.</param>
    Task<string> NextAsync(string documentType, DateOnly businessDate, Guid? tillId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// POS till series with the till number in the prefix (PLAN decision 3): "#PDV" + till "2" →
    /// "#PDV2-00008". One series per document type, till and fiscal year.
    /// </summary>
    Task<string> NextForTillAsync(string documentType, DateOnly businessDate, Guid tillId, string tillCode, CancellationToken cancellationToken = default) =>
        NextAsync(documentType, businessDate, tillId, cancellationToken);
}

/// <summary>A printer installed in Windows on the server PC.</summary>
public sealed record InstalledPrinter(string Name, bool IsDefault, bool IsOnline);

/// <summary>
/// Talks to the printers installed on the server PC. Implemented by the Hub (Windows GDI), so the
/// Settings module itself stays platform-neutral and testable.
/// </summary>
public interface IServerPrinterDriver
{
    IReadOnlyList<InstalledPrinter> ListInstalled();

    /// <summary>Prints page images at their real size. Returns null on success or an error message.</summary>
    Task<string?> PrintAsync(string printerName, string title, IReadOnlyList<byte[]> pagesPng, int rasterDpi, int copies, CancellationToken cancellationToken = default);
}

// ---- email (Hub outbox) ----------------------------------------------------------------------------

public static class EmailApi
{
    public const string Settings = "/api/v1/settings/email";

    /// <summary>POST <see cref="SendTestEmailRequest"/>: queues a test message and sends it at once.</summary>
    public const string Test = "/api/v1/settings/email/test";

    /// <summary>GET ?status= — recent outbox messages.</summary>
    public const string Outbox = "/api/v1/settings/email/outbox";

    public static string Retry(Guid id) => $"/api/v1/settings/email/outbox/{id}/retry";
}

public sealed record EmailSettingsDto(string? Host, int Port, bool UseSsl, string? UserName, bool HasPassword, string? FromAddress, string? FromName, bool IsEnabled);

/// <param name="Password">Null keeps the stored password; empty clears it.</param>
public sealed record SaveEmailSettingsRequest(string? Host, int Port, bool UseSsl, string? UserName, string? Password, string? FromAddress, string? FromName, bool IsEnabled);

public sealed record SendTestEmailRequest(string To);

/// <param name="Status">0 pending, 1 sent, 2 failed.</param>
public sealed record OutboxDto(Guid Id, string To, string Subject, string? AttachmentName, int Status, int Attempts, string? LastError, DateTime CreatedAtUtc,
    DateTime? SentAtUtc, string? SourceType);

/// <summary>Email a document: the PDF is attached; the message is optional.</summary>
public sealed record EmailDocumentRequest(string To, string? Message);

public sealed record EmailResult(bool Success, string? ErrorCode, string? ErrorMessage, Guid? Id = null)
{
    public static EmailResult Fail(string code, string message) => new(false, code, message);
}

/// <summary>One email to queue.</summary>
public sealed record EmailMessage(string To, string Subject, string Body, string? AttachmentName = null, byte[]? Attachment = null, string? SourceType = null,
    Guid? SourceId = null);

/// <summary>Queues emails in the Hub outbox (modules use this; the Hub sends in the background).</summary>
public interface IEmailOutbox
{
    Task<EmailResult> EnqueueAsync(EmailMessage message, CancellationToken cancellationToken = default);
}
