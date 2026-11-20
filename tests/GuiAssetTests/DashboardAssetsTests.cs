using System.Text.RegularExpressions;
using System.Xml.Linq;
using NetworkDiagnostic.GUI.Services;
using Xunit;

namespace GuiAssetTests;

/// <summary>
/// Regression tests over the REAL dashboard assets served by the app
/// (<see cref="DashboardAssets"/> in the GUI project). The v2.1.0 defect — a
/// second opening <c>&lt;script&gt;</c> where the closing tag of the main
/// script block belonged, which made the whole page script fail to parse so
/// no dashboard button worked — is exactly what these tests pin down.
/// </summary>
public sealed class DashboardAssetsTests
{
    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    /// <summary>Extracts the body of every script block, in document order.</summary>
    private static IReadOnlyList<string> ExtractScriptBodies(string html)
    {
        var bodies = new List<string>();
        var index = 0;
        while (true)
        {
            var open = html.IndexOf("<script>", index, StringComparison.Ordinal);
            if (open < 0) break;
            var close = html.IndexOf("</script>", open, StringComparison.Ordinal);
            Assert.True(close > open, "A <script> block is never closed.");
            bodies.Add(html[(open + "<script>".Length)..close]);
            index = close + "</script>".Length;
        }
        return bodies;
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fa")]
    public void Html_ScriptTagsAreBalanced(string language)
    {
        var html = DashboardAssets.ForLanguage(language);
        Assert.Equal(
            CountOccurrences(html, "<script>"),
            CountOccurrences(html, "</script>"));
        Assert.True(CountOccurrences(html, "<script>") >= 2,
            "Expected the main script block plus the service-worker registration block.");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fa")]
    public void Html_NoScriptBodyContainsALiteralScriptOpenTag(string language)
    {
        // A literal "<script>" inside a script body is invalid JavaScript and
        // kills the entire block at parse time (the v2.1.0 bug).
        foreach (var body in ExtractScriptBodies(DashboardAssets.ForLanguage(language)))
            Assert.DoesNotContain("<script>", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fa")]
    public void Html_ContainsClosingHtmlTag(string language)
    {
        Assert.Contains("</html>", DashboardAssets.ForLanguage(language), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fa")]
    public void Html_HasNoUnresolvedTemplatePlaceholders(string language)
    {
        var html = DashboardAssets.ForLanguage(language);
        // No WPF resource keys or template placeholders may leak into served HTML.
        Assert.DoesNotContain("{Str.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("{DynamicResource", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_FaVariantHasTheI18nDictionaryInjected()
    {
        // The English page keeps the empty dictionary slot; the Persian page must
        // have it replaced (BuildFa substitutes /*__I18N__*/{} with the dictionary).
        Assert.Contains("/*__I18N__*/{}", DashboardAssets.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("/*__I18N__*/{}", DashboardAssets.ForLanguage("fa"), StringComparison.Ordinal);
    }

    [Fact]
    public void ServiceWorker_UsesCurrentCacheName()
    {
        Assert.Contains("netdiag-shell-v2", DashboardAssets.ServiceWorker, StringComparison.Ordinal);
        Assert.DoesNotContain("netdiag-shell-v1", DashboardAssets.ServiceWorker, StringComparison.Ordinal);
    }

    [Fact]
    public void ServiceWorker_ActivateDeletesStaleCaches()
    {
        var sw = DashboardAssets.ServiceWorker;
        Assert.Contains("activate", sw, StringComparison.Ordinal);
        Assert.Contains("caches.delete", sw, StringComparison.Ordinal);
        // The cleanup must keep only the current cache.
        Assert.Contains("!== CACHE", sw, StringComparison.Ordinal);
    }

    [Fact]
    public void ServiceWorker_NeverCachesApiOrEvents()
    {
        var sw = DashboardAssets.ServiceWorker;
        Assert.Contains("/api/", sw, StringComparison.Ordinal);
        Assert.Contains("/events", sw, StringComparison.Ordinal);
    }
}

/// <summary>
/// File-level guard for the two GUI string dictionaries: every key added to one
/// language must exist in the other (the v2.2 Str.Vm.*/Str.Widget.* keys
/// included), otherwise the missing language silently falls back at runtime.
/// Locates the repo by walking up from the test assembly, per the repo layout.
/// </summary>
public sealed class StringsDictionaryParityTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName,
                    "src", "NetworkDiagnostic.GUI", "Themes", "Strings.en.xaml")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate src/NetworkDiagnostic.GUI/Themes above " + AppContext.BaseDirectory);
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

    [Fact]
    public void EnAndFaDictionaries_HaveIdenticalKeySets()
    {
        var root = FindRepoRoot();
        var themes = Path.Combine(root, "src", "NetworkDiagnostic.GUI", "Themes");
        var en = LoadKeys(Path.Combine(themes, "Strings.en.xaml"));
        var fa = LoadKeys(Path.Combine(themes, "Strings.fa.xaml"));
        var onlyEn = en.Except(fa).OrderBy(k => k).ToList();
        var onlyFa = fa.Except(en).OrderBy(k => k).ToList();
        Assert.True(onlyEn.Count == 0 && onlyFa.Count == 0,
            $"Dictionary key parity broken. Only in en: [{string.Join(", ", onlyEn)}]; " +
            $"only in fa: [{string.Join(", ", onlyFa)}]");
    }

    [Fact]
    public void Dictionaries_ContainTheV22RuntimeKeys()
    {
        var root = FindRepoRoot();
        var themes = Path.Combine(root, "src", "NetworkDiagnostic.GUI", "Themes");
        foreach (var file in new[] { "Strings.en.xaml", "Strings.fa.xaml" })
        {
            var keys = LoadKeys(Path.Combine(themes, file));
            foreach (var prefix in new[] { "Str.Vm.", "Str.Widget.", "Str.Nav.DiagnosticsLog" })
                Assert.True(keys.Any(k => k.StartsWith(prefix, StringComparison.Ordinal)),
                    $"{file} has no key starting with {prefix}.");
        }
    }

    [Fact]
    public void ViewModelLocalizationCallSites_UseKeysPresentInBothDictionaries()
    {
        // Every literal LocalizationService.Get("Str.…") call in the GUI sources
        // must resolve in both dictionaries — a missing key silently shows the
        // English fallback in the Persian UI.
        var root = FindRepoRoot();
        var themes = Path.Combine(root, "src", "NetworkDiagnostic.GUI", "Themes");
        var en = LoadKeys(Path.Combine(themes, "Strings.en.xaml"));
        var fa = LoadKeys(Path.Combine(themes, "Strings.fa.xaml"));
        var guiDir = Path.Combine(root, "src", "NetworkDiagnostic.GUI");
        var pattern = new Regex(@"LocalizationService\.Get\(\s*""(Str\.[^""]+)""");
        var missing = new SortedSet<string>();
        foreach (var file in Directory.EnumerateFiles(guiDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;
            foreach (Match match in pattern.Matches(File.ReadAllText(file)))
            {
                var key = match.Groups[1].Value;
                // Dynamic keys are composed at runtime (e.g. "Str.Nav." + title,
                // "Str.Group." + group); only fully literal keys are checked.
                if (key.EndsWith('.')) continue;
                if (!en.Contains(key) || !fa.Contains(key))
                    missing.Add($"{key} (in {Path.GetFileName(file)})");
            }
        }
        Assert.True(missing.Count == 0,
            "LocalizationService.Get keys missing from a dictionary: " + string.Join(", ", missing));
    }
}
