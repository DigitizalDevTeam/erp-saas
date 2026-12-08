using System.Net.Http;
using ErpPos.Desktop.Localization;
using ErpPos.Desktop.Services;
using ErpPos.Settings.Contracts;

namespace ErpPos.Desktop.Printing;

/// <summary>
/// Opens a document rendered by the Hub in the print preview, with this PC's printer for the
/// document's slot already chosen. Screens call this for every "Print" button.
/// </summary>
public static class DocumentPreview
{
    /// <summary>GETs the document; returns an error text to show, or null when the preview opened.</summary>
    public static Task<string?> ShowAsync(IdentityApi api, string route, string titleKey, string slot)
    {
        ArgumentNullException.ThrowIfNull(api);
        return ShowAsync(() => api.GetAsync<RenderedDocumentDto>(route), titleKey, slot);
    }

    /// <summary>POSTs the request (labels and other prints with a body).</summary>
    public static Task<string?> ShowAsync(IdentityApi api, string route, object body, string titleKey, string slot)
    {
        ArgumentNullException.ThrowIfNull(api);
        return ShowAsync(() => api.SendJsonAsync<RenderedDocumentDto>(HttpMethod.Post, route, body), titleKey, slot);
    }

    private static async Task<string?> ShowAsync(Func<Task<RenderedDocumentDto?>> fetch, string titleKey, string slot)
    {
        var t = LocalizationManager.Instance;
        try
        {
            var document = await fetch().ConfigureAwait(true);
            if (document is null)
            {
                return t["Print_NotAvailable"];
            }

            var setting = App.Services?.GetService(typeof(DocumentPrinter)) is DocumentPrinter printer
                ? await printer.ResolveAsync(slot).ConfigureAwait(true)
                : null;
            PdfPreviewWindow.Show(document, t[titleKey], setting);
            return null;
        }
        catch (HttpRequestException)
        {
            return t["Server_Unreachable"];
        }
    }
}
