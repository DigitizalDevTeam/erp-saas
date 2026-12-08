using ErpPos.Platform.Documents;

namespace ErpPos.Settings.Tests;

public class DocumentTests
{
    private static DocumentBranding Branding(string language) => new(
        "Demo Lda", "400000000", "Av. 25 de Setembro, Maputo", "+258 84 000 0000", "info@demo.co.mz", null,
        "#0A5C36", "Obrigado pela preferência.", null, language, "MZN");

    [Theory]
    [InlineData(PaperFormat.A4, "pt")]
    [InlineData(PaperFormat.Roll80, "pt")]
    [InlineData(PaperFormat.A4, "en")]
    public void SampleDocumentsArePdf(PaperFormat format, string language)
    {
        var doc = SampleDocuments.Create(format, Branding(language));
        var pdf = doc.Pdf;
        Assert.NotEmpty(doc.Pages);
        Assert.True(pdf.Length > 1000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
    }

    [Fact]
    public void MoneyFollowsDocumentLanguage()
    {
        Assert.Equal("1 234,50", Layouts.Money(1234.5m, "pt").Replace(' ', ' ').Replace(' ', ' '));
        Assert.Equal("1,234.50", Layouts.Money(1234.5m, "en"));
    }
}

public class DocumentSnapshotTests
{
    /// <summary>
    /// Writes sample pages to ERPPOS_SAMPLE_OUT when set (for visual checks); does nothing otherwise.
    /// </summary>
    [Fact]
    public void WriteSamplesWhenRequested()
    {
        var folder = Environment.GetEnvironmentVariable("ERPPOS_SAMPLE_OUT");
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }

        Directory.CreateDirectory(folder);
        var branding = new DocumentBranding("Demo Lda", "400000000", "Av. 25 de Setembro, Maputo", "+258 84 000 0000",
            "info@demo.co.mz", null, "#1F4E79", "Obrigado pela preferência.", null, "pt", "MZN");
        File.WriteAllBytes(Path.Combine(folder, "sample-roll80.png"), SampleDocuments.Create(PaperFormat.Roll80, branding).Pages[0]);
    }
}
