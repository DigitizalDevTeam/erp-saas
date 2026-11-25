using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace ErpPos.Platform.Documents;

/// <summary>
/// A document rendered by the Hub: the PDF (save / email) plus one PNG per page (preview and
/// printing on the PCs). Rendering only on the server means every PC prints exactly the same
/// result and needs no PDF engine of its own.
/// </summary>
/// <param name="Pdf">Vector PDF with embedded fonts.</param>
/// <param name="Pages">PNG per page at <see cref="RasterDpi"/>.</param>
public sealed record RenderedDocument(byte[] Pdf, IReadOnlyList<byte[]> Pages, int RasterDpi);

public static class DocumentRendering
{
    /// <summary>300 dpi keeps small receipt text and barcodes sharp on thermal and laser printers.</summary>
    public const int RasterDpi = 300;

    public static RenderedDocument Render(this IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var pdf = document.GeneratePdf();
        var pages = document.GenerateImages(new ImageGenerationSettings
        {
            ImageFormat = ImageFormat.Png,
            RasterDpi = RasterDpi,
        }).ToList();
        return new RenderedDocument(pdf, pages, RasterDpi);
    }
}
