using System.IO;
using System.Text.RegularExpressions;

namespace ErpPos.Desktop.Tests;

/// <summary>
/// XAML icon names are only parsed when a page opens, so a wrong one crashes that page at run time
/// ("Failed to create a 'SymbolRegular' from the text ..."). Check every name the desktop app uses.
/// </summary>
public sealed partial class IconNameTests
{
    [Fact]
    public void EveryIconNameInTheDesktopAppExists()
    {
        var valid = Enum.GetNames<Wpf.Ui.Controls.SymbolRegular>().ToHashSet(StringComparer.Ordinal);
        var root = Path.Combine(RepoRoot(), "src", "Apps", "ErpPos.Desktop");
        var wrong = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".xaml", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => Icon().Matches(File.ReadAllText(f))
                .Select(m => (File: Path.GetFileName(f), Name: m.Groups.Values.Skip(1).First(g => g.Success).Value)))
            .Where(x => !valid.Contains(x.Name))
            .Select(x => $"{x.File}: {x.Name}")
            .Distinct()
            .ToList();
        Assert.True(wrong.Count == 0, "Unknown icon names: " + string.Join(", ", wrong));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ErpPos.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    [GeneratedRegex(@"SymbolIcon (\w+)\}|Symbol=""(\w+)""|SymbolRegular\.(\w+)")]
    private static partial Regex Icon();
}
