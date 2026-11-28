using System.Text.RegularExpressions;
using NetworkDiagnostic.Core.Statistics;
using Xunit;

namespace GuiAssetTests;

/// <summary>
/// v3.0.0 (prompt §2.4): the token-contrast gate. Every text token —
/// desktop XAML themes, the shared ChartPalette, and the web
/// dashboard's CSS variables — must reach WCAG 4.5:1 against every
/// surface it can sit on, in BOTH themes. This is the automated form
/// of the owner's 2.9.2 finding ("dark theme texts are illegible at
/// normal brightness"); it fails the build if a token regresses.
/// </summary>
public sealed class ThemeContrastTests
{
    private const double MinimumRatio = 4.5;

    private static readonly string[] TextTokens =
        ["TextPrimary", "TextSecondary", "TextMuted", "Accent", "Good", "Warning", "Critical", "Info"];

    private static readonly string[] SurfaceTokens = ["Window", "Card", "Sidebar", "InputBg"];

    [Theory]
    [InlineData("Colors.Dark.xaml")]
    [InlineData("Colors.Light.xaml")]
    public void Every_text_token_reaches_4_5_on_every_surface(string themeFile)
    {
        var xaml = ReadTheme(themeFile);
        var surfaces = SurfaceTokens.ToDictionary(
            s => s, s => ParseColor(xaml, $"Color.{s}"));
        // PlotSurface is a brush literal, not a Color token.
        surfaces["PlotSurface"] = ParseBrush(xaml, "Brush.PlotSurface");

        foreach (var token in TextTokens)
        {
            var fg = ParseColor(xaml, $"Color.{token}");
            foreach (var (surface, bg) in surfaces)
                Assert.True(Contrast(fg, bg) >= MinimumRatio,
                    $"{themeFile}: {token} on {surface} = {Contrast(fg, bg):0.00}:1 (< {MinimumRatio})");
        }

        // Text drawn ON the accent fill (buttons) must also read.
        var accentText = ParseBrush(xaml, "Brush.AccentText");
        var accent = ParseColor(xaml, "Color.Accent");
        Assert.True(Contrast(accentText, accent) >= MinimumRatio,
            $"{themeFile}: AccentText on Accent = {Contrast(accentText, accent):0.00}:1");
    }

    [Fact]
    public void Chart_palette_text_and_muted_tokens_reach_4_5()
    {
        Assert.True(Contrast(ChartPalette.TextDarkHex, ChartPalette.CardDarkHex) >= MinimumRatio);
        Assert.True(Contrast(ChartPalette.MutedDarkHex, ChartPalette.CardDarkHex) >= MinimumRatio);
        Assert.True(Contrast(ChartPalette.MutedDarkHex, ChartPalette.WindowDarkHex) >= MinimumRatio);
        Assert.True(Contrast(ChartPalette.TextLightHex, ChartPalette.CardLightHex) >= MinimumRatio);
        Assert.True(Contrast(ChartPalette.MutedLightHex, ChartPalette.CardLightHex) >= MinimumRatio);
        Assert.True(Contrast(ChartPalette.MutedLightHex, ChartPalette.WindowLightHex) >= MinimumRatio);
    }

    [Fact]
    public void Web_dashboard_text_variables_reach_4_5()
    {
        var html = NetworkDiagnostic.Core.Services.DashboardAssets.Html;
        var dark = CssBlock(html, ":root");
        // The light tokens live in a second :root block under the
        // prefers-color-scheme media query.
        var mediaAt = html.IndexOf("prefers-color-scheme: light", StringComparison.Ordinal);
        Assert.True(mediaAt >= 0, "light media query not found");
        var light = CssBlock(html[mediaAt..], ":root");
        foreach (var (block, name) in new[] { (dark, "dark"), (light, "light") })
        {
            var text = CssVar(block, "--text");
            var text2 = CssVar(block, "--text2");
            foreach (var surface in new[] { "--window", "--card" })
            {
                var bg = CssVar(block, surface);
                Assert.True(Contrast(text, bg) >= MinimumRatio, $"web {name}: --text on {surface} = {Contrast(text, bg):0.00}:1");
                Assert.True(Contrast(text2, bg) >= MinimumRatio, $"web {name}: --text2 on {surface} = {Contrast(text2, bg):0.00}:1");
            }
        }
    }

    // ── helpers ─────────────────────────────────────────────────────

    private static string ReadTheme(string file)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "NetworkDiagnostic.GUI", "Themes", file));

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
        throw new DirectoryNotFoundException("repo root not found above " + AppContext.BaseDirectory);
    }

    private static string ParseColor(string xaml, string key)
    {
        var m = Regex.Match(xaml, $"<Color x:Key=\"{Regex.Escape(key)}\">(#[0-9A-Fa-f]{{8}})</Color>");
        Assert.True(m.Success, $"color token {key} not found");
        return m.Groups[1].Value;
    }

    private static string ParseBrush(string xaml, string key)
    {
        var m = Regex.Match(xaml, $"<SolidColorBrush x:Key=\"{Regex.Escape(key)}\" Color=\"(#[0-9A-Fa-f]{{8}})\"");
        Assert.True(m.Success, $"brush token {key} not found");
        return m.Groups[1].Value;
    }

    private static string CssBlock(string html, string selector)
    {
        var start = html.IndexOf(selector, StringComparison.Ordinal);
        Assert.True(start >= 0, $"CSS selector {selector} not found");
        var open = html.IndexOf('{', start);
        var close = html.IndexOf('}', open);
        return html[open..close];
    }

    private static string CssVar(string block, string name)
    {
        var m = Regex.Match(block, $"{Regex.Escape(name)}\\s*:\\s*(#[0-9A-Fa-f]{{6}})");
        Assert.True(m.Success, $"CSS var {name} not found");
        return m.Groups[1].Value;
    }

    /// <summary>WCAG contrast ratio between two #AARRGGBB or #RRGGBB colours (alpha composited over the background is the caller's concern; tokens here are opaque).</summary>
    private static double Contrast(string fgHex, string bgHex)
    {
        var l1 = Luminance(fgHex);
        var l2 = Luminance(bgHex);
        if (l1 < l2) (l1, l2) = (l2, l1);
        return (l1 + 0.05) / (l2 + 0.05);
    }

    private static double Luminance(string hex)
    {
        var h = hex.TrimStart('#');
        if (h.Length == 8) h = h[2..];
        double Channel(int i)
        {
            var c = Convert.ToInt32(h.Substring(i, 2), 16) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }
}
