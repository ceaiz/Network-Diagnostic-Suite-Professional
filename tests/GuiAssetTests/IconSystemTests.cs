using System.Text.RegularExpressions;
using System.Xml.Linq;
using NetworkDiagnostic.Core.Services;
using Xunit;

namespace GuiAssetTests;

/// <summary>
/// v2.7.0 Phase 0.2 + 0.3 source-level guards: the global DataGrid style must
/// not force read-only (the multi-target settings defect), display grids must
/// opt into read-only explicitly, and the WPF UI must use ONE icon system —
/// stroke vector paths bound directly (NavItem.IconPath / ToolDefinition.IconPath),
/// never the Segoe MDL2 glyph font or title-matched triggers.
/// </summary>
public sealed class IconSystemTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName,
                    "src", "NetworkDiagnostic.GUI", "Themes", "Controls.xaml")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate the repo root above " + AppContext.BaseDirectory);
    }

    private static string ReadGui(params string[] parts) =>
        File.ReadAllText(Path.Combine([FindRepoRoot(), "src", "NetworkDiagnostic.GUI", .. parts]));

    [Fact]
    public void GlobalDataGridStyle_DoesNotSetIsReadOnly()
    {
        var controls = ReadGui("Themes", "Controls.xaml");
        var start = controls.IndexOf("<Style TargetType=\"DataGrid\">", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = controls.IndexOf("</Style>", start, StringComparison.Ordinal);
        var style = controls[start..end];
        Assert.DoesNotContain("IsReadOnly", style, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsTargetsGrid_IsExplicitlyEditable()
    {
        var page = ReadGui("Controls", "SettingsPage.xaml");
        Assert.Contains("MonitorTargetEdits", page, StringComparison.Ordinal);
        Assert.Contains("IsReadOnly=\"False\"", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("HistoryPage.xaml")]
    [InlineData("ReportsPage.xaml")]
    [InlineData("AppDiagnosticsPage.xaml")]
    [InlineData("MonitoringPage.xaml")]
    [InlineData("TrafficInspectorPage.xaml")]
    public void DisplayGridPages_DeclareReadOnlyExplicitly(string file)
    {
        var page = ReadGui("Controls", file);
        Assert.Contains("IsReadOnly=\"True\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public void NavItems_AllHaveNonEmptyIconPath()
    {
        var vm = ReadGui("ViewModels", "MainViewModel.cs");
        var matches = Regex.Matches(vm, @"new NavItem\(""[^""]+"", ""([^""]+)""");
        Assert.True(matches.Count >= 12, $"Found {matches.Count} NavItem icon paths.");
        foreach (Match m in matches)
        {
            Assert.False(string.IsNullOrWhiteSpace(m.Groups[1].Value));
            Assert.StartsWith("M", m.Groups[1].Value, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("Glyph", vm, StringComparison.Ordinal);
    }

    [Fact]
    public void MainWindow_NavBindsIconPathDirectly_NoTitleTriggers()
    {
        var window = ReadGui("MainWindow.xaml");
        Assert.Contains("Data=\"{Binding IconPath}\"", window, StringComparison.Ordinal);
        Assert.DoesNotContain("DataTrigger Binding=\"{Binding Title}\"", window, StringComparison.Ordinal);
    }

    [Fact]
    public void Tools_AllHaveDistinctNonEmptyIconPaths_AndPageRendersPath()
    {
        var vm = ReadGui("ViewModels", "ToolsViewModel.cs");
        var matches = Regex.Matches(vm, @"new\(ToolKind\.\w+, L\(""[^""]+"", ""[^""]+""\), ""([^""]+)""");
        Assert.True(matches.Count >= 27, $"Found {matches.Count} tool icon paths.");
        var paths = matches.Select(m => m.Groups[1].Value).ToList();
        Assert.All(paths, p => Assert.False(string.IsNullOrWhiteSpace(p)));
        Assert.Equal(paths.Count, paths.Distinct(StringComparer.Ordinal).Count());
        var page = ReadGui("Controls", "ToolsPage.xaml");
        Assert.Contains("Data=\"{Binding IconPath}\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Glyph", page, StringComparison.Ordinal);
    }

    [Fact]
    public void GuiUi_HasNoSegoeMdl2OrGlyphRendering()
    {
        var guiDir = Path.Combine(FindRepoRoot(), "src", "NetworkDiagnostic.GUI");
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(guiDir, "*.*", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;
            if (!file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) &&
                !file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                continue;
            var text = File.ReadAllText(file);
            if (text.Contains("Segoe MDL2", StringComparison.Ordinal) || text.Contains("Glyph", StringComparison.Ordinal))
                offenders.Add(Path.GetFileName(file));
        }
        Assert.True(offenders.Count == 0, "Glyph/Segoe MDL2 remains in: " + string.Join(", ", offenders));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fa")]
    public void Dashboard_StaticSvgIconsAreWellFormed(string language)
    {
        var html = DashboardAssets.ForLanguage(language);
        var blocks = Regex.Matches(html, @"<svg\b[^>]*aria-hidden=""true""[^>]*>.*?</svg>", RegexOptions.Singleline);
        Assert.True(blocks.Count >= 4, $"Found {blocks.Count} static svg icons.");
        foreach (Match block in blocks)
        {
            Assert.Contains("viewBox=", block.Value, StringComparison.Ordinal);
            // Must parse as well-formed XML (balanced tags).
            XElement.Parse(block.Value);
        }
    }

    [Fact]
    public void Dashboard_IconPngIsRealPng_AndServerRouteIsWired()
    {
        var icon = DashboardAssets.IconPng;
        Assert.NotNull(icon);
        Assert.True(icon!.Length > 8);
        // PNG magic: 89 50 4E 47 0D 0A 1A 0A
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, icon.Take(4).ToArray());
        var root = FindRepoRoot();
        var server = File.ReadAllText(Path.Combine(root,
            "src", "NetworkDiagnostic.Core", "Services", "DashboardHttpServer.cs"));
        Assert.Contains("\"/icon.png\"", server, StringComparison.Ordinal);
        Assert.Contains("PwaIconPng", server, StringComparison.Ordinal);
        var guiHost = ReadGui("Services", "WebDashboardService.cs");
        Assert.Contains("PwaIconPng = DashboardAssets.IconPng", guiHost, StringComparison.Ordinal);
    }
}
