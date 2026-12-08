using System.Globalization;
using System.Text;

namespace ErpPos.Platform.Documents;

/// <summary>
/// Code 128 barcodes as SVG, so labels and receipts print sharp at any size without an extra
/// library. Code set C (digit pairs) is used for even-length numbers such as EAN codes, code set B
/// for everything else. Any USB / handheld scanner reads Code 128.
/// </summary>
public static class Code128
{
    /// <summary>Bar / space widths of the 107 symbols (0–102 data, 103–105 start A/B/C, 106 stop).</summary>
    public static IReadOnlyList<string> Patterns { get; } =
    [
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213",
        "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132",
        "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211",
        "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331",
        "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111",
        "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214",
        "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141",
        "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141",
        "114131", "311141", "411131", "211412", "211214", "211232", "2331112",
    ];

    private const int StartB = 104;
    private const int StartC = 105;
    private const int Stop = 106;

    /// <summary>Quiet zone each side, in modules (the standard asks for at least 10).</summary>
    private const int Quiet = 10;

    /// <summary>True when the text can be encoded (printable ASCII, 1–48 characters).</summary>
    public static bool CanEncode(string? text) =>
        !string.IsNullOrEmpty(text) && text.Length <= 48 && text.All(c => c is >= ' ' and <= '~');

    /// <summary>Symbol values including start, checksum and stop.</summary>
    public static IReadOnlyList<int> Encode(string text)
    {
        if (!CanEncode(text))
        {
            throw new ArgumentException("Code 128 needs 1–48 printable ASCII characters.", nameof(text));
        }

        var values = new List<int>();
        if (text.Length % 2 == 0 && text.Length >= 2 && text.All(char.IsAsciiDigit))
        {
            values.Add(StartC);
            for (var i = 0; i < text.Length; i += 2)
            {
                values.Add(int.Parse(text.AsSpan(i, 2), NumberStyles.None, CultureInfo.InvariantCulture));
            }
        }
        else
        {
            values.Add(StartB);
            values.AddRange(text.Select(c => c - 32));
        }

        values.Add(Checksum(values));
        values.Add(Stop);
        return values;
    }

    /// <summary>Start value + Σ(position × value), modulo 103.</summary>
    public static int Checksum(IReadOnlyList<int> startAndData)
    {
        var sum = startAndData[0];
        for (var i = 1; i < startAndData.Count; i++)
        {
            sum += i * startAndData[i];
        }

        return sum % 103;
    }

    /// <summary>Width in modules, quiet zones included (to size the printed barcode).</summary>
    public static int Modules(string text) => Encode(text).Sum(v => Patterns[v].Sum(c => c - '0')) + (2 * Quiet);

    /// <summary>
    /// The barcode as SVG: one unit = one module, bars only (the readable text is printed by the
    /// document, in the document font). Scale it to the width wanted; the height stretches.
    /// </summary>
    public static string Svg(string text, int heightModules = 40)
    {
        var modules = string.Concat(Encode(text).Select(v => Patterns[v]));
        var width = modules.Sum(c => c - '0') + (2 * Quiet);
        var svg = new StringBuilder();
        svg.Append(CultureInfo.InvariantCulture,
            $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {width} {heightModules}\" preserveAspectRatio=\"none\" shape-rendering=\"crispEdges\">");
        var x = Quiet;
        var bar = true;
        foreach (var w in modules.Select(c => c - '0'))
        {
            if (bar)
            {
                svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{x}\" y=\"0\" width=\"{w}\" height=\"{heightModules}\" fill=\"#000\"/>");
            }

            x += w;
            bar = !bar;
        }

        svg.Append("</svg>");
        return svg.ToString();
    }
}
