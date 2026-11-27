using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace GuiAssetTests;

/// <summary>
/// v2.9.0 (Part B, item 12) accessibility + localization gates:
/// (1) every <c>{DynamicResource Str.*}</c> referenced from any page's
/// XAML exists in BOTH string dictionaries (a missing key renders as an
/// empty label in one language); (2) the theme colour pairs that carry
/// text meet WCAG AA contrast (≥ 4.5:1) in BOTH themes — primary and
/// secondary text on every surface colour, the status colours on card,
/// and the on-accent foreground on the accent fill.
/// </summary>
public sealed class AccessibilityAssetTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName,
                    "src", "NetworkDiagnostic.GUI", "Themes", "Colors.Dark.xaml")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate src/NetworkDiagnostic.GUI/Themes above " + AppContext.BaseDirectory);
    }

    private static string GuiDir() => Path.Combine(FindRepoRoot(), "src", "NetworkDiagnostic.GUI");

    private static HashSet<string> LoadKeys(string path)
    {
        var doc = XDocument.Load(path);
        var keyAttr = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
        return doc.Descendants()
            .Select(e => e.Attribute(keyAttr)?.Value)
            .Where(v => v is not null)
            .Select(v => v!)
            .ToHashSet(StringComparer.Ordinal);
    }

    [Fact]
    public void XamlStringReferences_ExistInBothDictionaries()
    {
        var themes = Path.Combine(GuiDir(), "Themes");
        var en = LoadKeys(Path.Combine(themes, "Strings.en.xaml"));
        var fa = LoadKeys(Path.Combine(themes, "Strings.fa.xaml"));
        var reference = new Regex(@"\{(?:DynamicResource|StaticResource)\s+(Str\.[A-Za-z0-9_.]+)\}");
        var missing = new SortedSet<string>();
        foreach (var file in Directory.EnumerateFiles(GuiDir(), "*.xaml", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;
            if (file.Contains($"{Path.DirectorySeparatorChar}Themes{Path.DirectorySeparatorChar}"))
                continue;
            foreach (Match match in reference.Matches(File.ReadAllText(file)))
            {
                var key = match.Groups[1].Value;
                if (!en.Contains(key) || !fa.Contains(key))
                    missing.Add($"{Path.GetFileName(file)}: {key}");
            }
        }
        Assert.True(missing.Count == 0,
            "XAML references string keys missing from a dictionary: " + string.Join(", ", missing));
    }

    [Fact]
    public void ThemeTextContrast_MeetsWcagAaInBothThemes()
    {
        var themes = Path.Combine(GuiDir(), "Themes");
        var failures = new List<string>();
        foreach (var theme in new[] { "Dark", "Light" })
        {
            var colors = LoadColors(Path.Combine(themes, $"Colors.{theme}.xaml"));
            (string Fg, string Bg)[] pairs =
            [
                ("Color.TextPrimary", "Color.Window"),
                ("Color.TextPrimary", "Color.Card"),
                ("Color.TextPrimary", "Color.InputBg"),
                ("Color.TextPrimary", "Color.Sidebar"),
                ("Color.TextSecondary", "Color.Window"),
                ("Color.TextSecondary", "Color.Card"),
                ("Color.TextSecondary", "Color.Sidebar"),
                ("Color.Good", "Color.Card"),
                ("Color.Warning", "Color.Card"),
                ("Color.Critical", "Color.Card"),
                ("Color.Info", "Color.Card"),
                ("Brush.AccentText", "Color.Accent")
            ];
            foreach (var (fg, bg) in pairs)
            {
                var ratio = Contrast(colors[fg], colors[bg]);
                if (ratio < 4.5)
                    failures.Add($"{theme}: {fg} on {bg} = {ratio:0.00}:1 (< 4.5)");
            }
        }
        Assert.True(failures.Count == 0, "WCAG AA contrast failures: " + string.Join("; ", failures));
    }

    /// <summary>All colours of a theme file: Color entries plus
    /// SolidColorBrush entries with a literal colour, keyed by their
    /// x:Key, as 6-digit hex.</summary>
    private static Dictionary<string, string> LoadColors(string path)
    {
        var text = File.ReadAllText(path);
        var colors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(text,
            "<Color x:Key=\"([^\"]+)\">#FF([0-9A-Fa-f]{6})</Color>"))
            colors[m.Groups[1].Value] = m.Groups[2].Value;
        foreach (Match m in Regex.Matches(text,
            "<SolidColorBrush x:Key=\"([^\"]+)\" Color=\"#FF([0-9A-Fa-f]{6})\"/>"))
            colors[m.Groups[1].Value] = m.Groups[2].Value;
        // Brushes defined via a Color reference resolve through it.
        foreach (Match m in Regex.Matches(text,
            "<SolidColorBrush x:Key=\"([^\"]+)\" Color=\"\\{StaticResource (Color\\.[^}]+)\\}\"/>"))
            if (colors.TryGetValue(m.Groups[2].Value, out var hex))
                colors[m.Groups[1].Value] = hex;
        return colors;
    }

    private static double Contrast(string hexA, string hexB)
    {
        var la = Luminance(hexA);
        var lb = Luminance(hexB);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        double Channel(int offset)
        {
            var c = Convert.ToInt32(hex.Substring(offset, 2), 16) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }
}
