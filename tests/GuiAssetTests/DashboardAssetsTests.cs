using System.Text.RegularExpressions;
using System.Xml.Linq;
using NetworkDiagnostic.Core.Services;
using Xunit;

namespace GuiAssetTests;

/// <summary>
/// Regression tests over the REAL dashboard assets served by the app
/// (<see cref="DashboardAssets"/>, in Core since v2.3.0 — it lived in the GUI
/// project before the move that let the Windows Service host serve the full
/// SPA). The v2.1.0 defect — a second opening <c>&lt;script&gt;</c> where the
/// closing tag of the main script block belonged, which made the whole page
/// script fail to parse so no dashboard button worked — is exactly what these
/// tests pin down.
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
    private static List<string> ExtractScriptBodies(string html)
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
    public void Html_HasLiveTrafficSectionWithTheFullChartSet()
    {
        // v2.8.0 Part E: the Live Traffic section exists with the Part D
        // chart set (multi-series throughput, protocol donut, destination
        // + GeoIP country bars, hour-of-day heatmap).
        var html = DashboardAssets.Html;
        Assert.Contains("data-view=\"traffic\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"view-traffic\"", html, StringComparison.Ordinal);
        foreach (var id in new[] { "c-tput", "c-proto", "c-dest", "c-country", "c-heat" })
            Assert.Contains($"id=\"{id}\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_HasMultiTargetSectionAndArcGauge()
    {
        // v2.8.0 items 11/17: the monitoring view carries the multi-target
        // grid + overlay canvas, and the dashboard carries the arc gauge.
        var html = DashboardAssets.Html;
        Assert.Contains("id=\"mtTable\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"c-mt\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"c-gauge\"", html, StringComparison.Ordinal);
        Assert.Contains("drawGauge", html, StringComparison.Ordinal);
        Assert.Contains("drawMulti", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_WindowIsAnchoredToTheData_NotOnlyTheViewerClock()
    {
        // v2.9.1 (Item 2): the empty-charts defect. windowed() used to
        // cut at (viewer now − window): any viewer clock behind the
        // sample clock emptied every chart while the stat cards stayed
        // alive. The page must anchor the window to the newest sample.
        var html = DashboardAssets.Html;
        Assert.Contains("function windowAnchor(points)", html, StringComparison.Ordinal);
        Assert.Contains("windowAnchor(points) - windowMinutes*60", html, StringComparison.Ordinal);
        Assert.DoesNotContain("const cut = (Date.now()/1000) - windowMinutes*60;", html, StringComparison.Ordinal);
        // The misleading caption is gone with the defect:
        Assert.DoesNotContain("the server only keeps the last", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_GaugeUsesTheFittedGeometry_NotTheFullHeightRadius()
    {
        // v3.0.0: the gauge geometry comes from the shared ChartPanel
        // model — gaugeGeometry delegates to CP.gauge (the exact
        // mirror of C# GaugeModel.Compute, bounds-tested by
        // WebGaugeGeometryTests + ChartPanelModelTests). Neither the
        // pre-2.9.1 full-height formula nor the 2.9.1 offset formula
        // may come back.
        var html = DashboardAssets.Html;
        Assert.Contains("function gaugeGeometry(w, h, lw)", html, StringComparison.Ordinal);
        Assert.Contains("gaugeGeometry(w, h, 17)", html, StringComparison.Ordinal);
        Assert.Contains("return CP.gauge(w, h, lw);", html, StringComparison.Ordinal);
        Assert.DoesNotContain("(h - pad - cy) * Math.SQRT2", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Math.min(w/2 - 16, h - 44)", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_ContainsTheChartPanelSharedModel()
    {
        // v3.0.0 (§2.2): the web half of the shared chart contract —
        // identity dedupe, gap segmentation, clamped smoothing and
        // the gauge model — ships in the page as the CP module, the
        // same rules the C# ChartPanelModel enforces on the desktop.
        var html = DashboardAssets.Html;
        Assert.Contains("const CP = {", html, StringComparison.Ordinal);
        Assert.Contains("dedupe(series)", html, StringComparison.Ordinal);
        Assert.Contains("segments(points)", html, StringComparison.Ordinal);
        Assert.Contains("shouldSmooth(run)", html, StringComparison.Ordinal);
        Assert.Contains("emit(run, smooth)", html, StringComparison.Ordinal);
        Assert.Contains("gauge(w, h, lw)", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_LineChartsDrawThroughTheSharedModel_NotLegacySmoothing()
    {
        // v3.0.0 (Stage B): both web line-chart paths stroke the shared
        // model's emitted points (CP.segments + CP.emit via cpStroke /
        // cpFill), drawMulti dedupes series identity through CP, and
        // the retired midpoint-quadratic smoother is gone for good.
        var html = DashboardAssets.Html;
        Assert.Contains("function cpStroke(ctx, points, X, Y)", html, StringComparison.Ordinal);
        Assert.Contains("function cpFill(ctx, points, X, Y, baseY)", html, StringComparison.Ordinal);
        Assert.Contains("CP.dedupe(seriesList.map(", html, StringComparison.Ordinal);
        Assert.Contains("cpStroke(ctx, s.points, X, Y)", html, StringComparison.Ordinal);
        Assert.DoesNotContain("function smoothPath(", html, StringComparison.Ordinal);
        Assert.DoesNotContain("smoothPath(ctx", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_ChartFailuresAreSurfaced_NeverSwallowed()
    {
        // v2.9.2 (Bug 3): two releases shipped "stats live, charts
        // blank" because a render exception died in the SSE handler's
        // empty catch. The page must isolate every chart draw, log to
        // the console, and show the failure in the chart-error bar.
        var html = DashboardAssets.Html;
        Assert.Contains("id=\"chartError\"", html, StringComparison.Ordinal);
        Assert.Contains("function chartError(err)", html, StringComparison.Ordinal);
        Assert.Contains("function safeDraw(fn)", html, StringComparison.Ordinal);
        Assert.Contains("safeDraw(() => draw($(\"c-lat\")", html, StringComparison.Ordinal);
        Assert.Contains("safeDraw(() => drawGauge($(\"c-gauge\")", html, StringComparison.Ordinal);
        Assert.Contains("console.error(\"Dashboard frame error:\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("ignore malformed frame", html, StringComparison.Ordinal);
        Assert.DoesNotContain("catch(err){}", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_ChartsRedrawOnResizeVisibilityAndViewSwitch()
    {
        // v2.9.2 (Bug 3): a canvas first drawn at 0 size (hidden view)
        // stayed blank; the page must guard zero-size draws and redraw
        // from the last snapshot on resize, visibility and nav changes.
        var html = DashboardAssets.Html;
        Assert.Contains("function canvasUsable(canvas)", html, StringComparison.Ordinal);
        Assert.Contains("ResizeObserver", html, StringComparison.Ordinal);
        Assert.Contains("visibilitychange", html, StringComparison.Ordinal);
        Assert.Contains("if(lastSnap) render(lastSnap);", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_MonitoringStateIsShownOnce_NotDuplicated()
    {
        // v2.9.2 (Bug 3): the monitoring view showed "· Running" twice —
        // in the heading and beside the Start/Stop buttons.
        var html = DashboardAssets.Html;
        Assert.Contains("id=\"monState\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("monCtlState", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_ZeroSamplesShowDashes_NotInventedScores()
    {
        // v2.9.2 (Bug 5): with zero samples the stat cards showed
        // "Availability 100.0%" and "Stability 0/100". The cards must
        // be guarded by the sample count, like the desktop header.
        var html = DashboardAssets.Html;
        Assert.Contains("const hasSamples = snap.monitoring.sampleCount > 0;", html, StringComparison.Ordinal);
        Assert.Contains("hasSamples ? snap.monitoring.availabilityPercent.toFixed(1)+\"%\" : \"—\"", html, StringComparison.Ordinal);
        Assert.Contains("hasSamples ? snap.monitoring.stabilityScore.toFixed(0)+\"/100\" : \"—\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_RangeSelectorMatchesTheDesktopRanges()
    {
        // v2.8.0 item 13: 1m / 5m / 1h / 24h on both surfaces.
        var html = DashboardAssets.Html;
        foreach (var mins in new[] { "1", "5", "60", "1440" })
            Assert.Contains($"data-mins=\"{mins}\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_ChartPaletteMatchesTheCoreSingleSource()
    {
        // v2.8.0 Part D single-source rule: the SPA's literal palette (JS
        // PAL/HEAT arrays + CSS tokens) must equal Core ChartPalette's
        // values, so desktop and web can never drift apart silently.
        var html = DashboardAssets.Html;
        foreach (var hex in NetworkDiagnostic.Core.Statistics.ChartPalette.SeriesHex)
            Assert.Contains(hex, html, StringComparison.Ordinal);
        foreach (var hex in NetworkDiagnostic.Core.Statistics.ChartPalette.HeatRampHex)
            Assert.Contains(hex, html, StringComparison.Ordinal);
        Assert.Contains(NetworkDiagnostic.Core.Statistics.ChartPalette.TextDarkHex, html, StringComparison.Ordinal);
        Assert.Contains(NetworkDiagnostic.Core.Statistics.ChartPalette.TextLightHex, html, StringComparison.Ordinal);
        Assert.Contains(NetworkDiagnostic.Core.Statistics.ChartPalette.GridDarkHex, html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_FaVariantHasTheLiveTrafficNav()
    {
        var fa = DashboardAssets.ForLanguage("fa");
        Assert.Contains("ترافیک زنده", fa, StringComparison.Ordinal);
        Assert.Contains("\"Inbound\": \"ورودی\"", fa, StringComparison.Ordinal);
    }

    [Fact]
    public void ServiceWorker_UsesCurrentCacheName()
    {
        // Cache name bumped v2 -> v3 in v2.3.0 (the activate handler deletes
        // every non-current cache, so v1/v2 shells are cleaned up on update).
        Assert.Contains("netdiag-shell-v3", DashboardAssets.ServiceWorker, StringComparison.Ordinal);
        Assert.DoesNotContain("netdiag-shell-v2", DashboardAssets.ServiceWorker, StringComparison.Ordinal);
        Assert.DoesNotContain("netdiag-shell-v1", DashboardAssets.ServiceWorker, StringComparison.Ordinal);
    }

    [Fact]
    public void DashboardAssets_LiveInTheCoreAssembly()
    {
        // v2.3.0 move guard: the assets must come from Core (referenced by both
        // the GUI and the Windows Service host), not from the GUI assembly.
        Assert.Equal("NetworkDiagnostic.Core",
            typeof(DashboardAssets).Assembly.GetName().Name);
    }

    [Fact]
    public void Html_HttpChartIsLabelledAsHeadProbe()
    {
        // The HTTP probe is a lightweight HEAD request (v2.3.0): the section
        // heading and the chart's tooltip label must say so, in place of the
        // old full-load wording.
        var html = DashboardAssets.Html;
        Assert.Contains("<h3>HTTP response (HEAD) (ms)</h3>", html, StringComparison.Ordinal);
        Assert.Contains("t(\"HTTP response (HEAD)\")", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<h3>HTTP response (ms)</h3>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("label: t(\"HTTP response\")", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_FaVariantLabelsTheHttpChartAsHeadProbe()
    {
        var fa = DashboardAssets.ForLanguage("fa");
        // Static heading translation and the i18n dictionary entry for the
        // chart label both carry the (HEAD) marker.
        Assert.Contains("پاسخ HTTP (HEAD)", fa, StringComparison.Ordinal);
        Assert.Contains("\"HTTP response (HEAD)\": \"پاسخ HTTP (HEAD)\"", fa, StringComparison.Ordinal);
        Assert.DoesNotContain("<h3>HTTP response (ms)</h3>", fa, StringComparison.Ordinal);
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

    /// <summary>v2.8.0 (item 24): the in-app HTTPS certificate-trust guide —
    /// its strings exist in BOTH dictionaries and the Settings page's
    /// dashboard section actually surfaces them.</summary>
    [Fact]
    public void CertTrustGuide_StringsExistInBothDictionaries_AndSettingsPageUsesThem()
    {
        var root = FindRepoRoot();
        var themes = Path.Combine(root, "src", "NetworkDiagnostic.GUI", "Themes");
        string[] guideKeys =
        [
            "Str.Settings.CertTrustGuide", "Str.Settings.CertTrustGuideWhy",
            "Str.Settings.CertTrustGuideVerify", "Str.Settings.CertTrustGuideWindows",
            "Str.Settings.CertTrustGuideAndroid", "Str.Settings.CertTrustGuideIos",
        ];
        foreach (var file in new[] { "Strings.en.xaml", "Strings.fa.xaml" })
        {
            var keys = LoadKeys(Path.Combine(themes, file));
            foreach (var key in guideKeys)
                Assert.True(keys.Contains(key), $"{file} is missing {key}");
        }
        var page = File.ReadAllText(Path.Combine(root,
            "src", "NetworkDiagnostic.GUI", "Controls", "SettingsPage.xaml"));
        foreach (var key in guideKeys)
            Assert.Contains(key, page);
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

    private static Dictionary<string, string> LoadEntries(string path)
    {
        var doc = XDocument.Load(path);
        var keyAttr = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in doc.Descendants())
        {
            var key = e.Attribute(keyAttr)?.Value;
            if (key is not null) entries[key] = e.Value;
        }
        return entries;
    }

    private static SortedSet<string> Placeholders(string value) =>
        new(Regex.Matches(value, @"\{(\d+)(?:[^{}]*)?\}").Select(m => m.Groups[1].Value));

    [Fact]
    public void EnAndFaDictionaries_HaveIdenticalPlaceholderSetsPerKey()
    {
        // A format template whose Persian twin drops or adds a {n} placeholder
        // throws FormatException (or silently loses data) at runtime in one
        // language only — parity of the placeholder SET per key is required,
        // not just parity of the key sets (v2.3.0 round 3).
        var root = FindRepoRoot();
        var themes = Path.Combine(root, "src", "NetworkDiagnostic.GUI", "Themes");
        var en = LoadEntries(Path.Combine(themes, "Strings.en.xaml"));
        var fa = LoadEntries(Path.Combine(themes, "Strings.fa.xaml"));
        var mismatched = en.Keys.Intersect(fa.Keys)
            .Where(k => !Placeholders(en[k]).SetEquals(Placeholders(fa[k])))
            .OrderBy(k => k).ToList();
        Assert.True(mismatched.Count == 0,
            "Placeholder sets differ between en and fa for: " + string.Join(", ", mismatched));
    }

    [Fact]
    public void Dictionaries_ContainTheV23Round3Keys()
    {
        var root = FindRepoRoot();
        var themes = Path.Combine(root, "src", "NetworkDiagnostic.GUI", "Themes");
        foreach (var file in new[] { "Strings.en.xaml", "Strings.fa.xaml" })
        {
            var keys = LoadKeys(Path.Combine(themes, file));
            foreach (var prefix in new[]
            {
                "Str.Tools.Catalog.", "Str.Tools.Label.", "Str.Vm.Tools.Out.",
                "Str.Vm.Dashboard.", "Str.Vm.History.", "Str.Vm.Reports.",
                "Str.Vm.Timeline.", "Str.Vm.About.",
                "Str.Vm.Monitoring.Gateway",
                "Str.Vm.Monitoring.HttpSeriesLabel",
            })
                Assert.True(keys.Any(k => k.StartsWith(prefix, StringComparison.Ordinal)),
                    $"{file} has no key starting with {prefix}.");
            Assert.True(keys.Count >= 800,
                $"{file} has {keys.Count} keys; the v2.3.0 round-3 dictionaries hold 800+.");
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
