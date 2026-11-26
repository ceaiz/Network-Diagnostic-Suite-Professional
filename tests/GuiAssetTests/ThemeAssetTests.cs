using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace GuiAssetTests;

/// <summary>
/// v2.7.0 (Phase 2, Chunk E1) design-system guards: page XAML must take its
/// colours from the theme dictionaries (Themes/Colors.*.xaml) through
/// DynamicResource, never from hex literals — a literal renders identically
/// in both themes and silently breaks one of them. The two colour
/// dictionaries must also define the identical key set, or the missing
/// theme falls back to a stale brush. Semantic exceptions live in code,
/// not XAML (chart series palette, status colours in MiniWidgetWindow's
/// code-behind), and are out of this guard's scope by construction.
/// </summary>
public sealed class ThemeAssetTests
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

    [Fact]
    public void PageXaml_HasNoHexColorLiteralsOutsideTheThemeDictionaries()
    {
        var hex = new Regex(@"#[0-9A-Fa-f]{6,8}\b");
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(GuiDir(), "*.xaml", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;
            // The theme dictionaries are where literals belong.
            if (file.Contains($"{Path.DirectorySeparatorChar}Themes{Path.DirectorySeparatorChar}"))
                continue;
            foreach (Match match in hex.Matches(File.ReadAllText(file)))
                offenders.Add($"{Path.GetFileName(file)}: {match.Value}");
        }
        Assert.True(offenders.Count == 0,
            "Hex colour literals outside Themes/: " + string.Join(", ", offenders));
    }

    [Fact]
    public void ColorDictionaries_HaveIdenticalKeySets()
    {
        var themes = Path.Combine(GuiDir(), "Themes");
        var dark = LoadKeys(Path.Combine(themes, "Colors.Dark.xaml"));
        var light = LoadKeys(Path.Combine(themes, "Colors.Light.xaml"));
        var onlyDark = dark.Except(light).OrderBy(k => k).ToList();
        var onlyLight = light.Except(dark).OrderBy(k => k).ToList();
        Assert.True(onlyDark.Count == 0 && onlyLight.Count == 0,
            $"Colour key parity broken. Only in Dark: [{string.Join(", ", onlyDark)}]; " +
            $"only in Light: [{string.Join(", ", onlyLight)}]");
    }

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
}
