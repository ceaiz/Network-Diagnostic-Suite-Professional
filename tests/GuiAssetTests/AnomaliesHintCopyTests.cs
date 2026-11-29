using System.Text.RegularExpressions;
using Xunit;

namespace GuiAssetTests;

/// <summary>
/// v3.0.0 (Tier 2): the Active Anomalies copy wart from the owner's
/// §4 smoke — the hint rendered "Likely cause: Likely a local gateway
/// problem …" (the prefix duplicated the prose's own "Likely") and it
/// rendered above "No active anomalies.", contradicting the empty
/// state. Pins: neither language's hint prose starts with the
/// duplicated hedge (the prefix already carries it), and the
/// Monitoring page collapses the hint when there are no anomalies.
/// </summary>
public sealed class AnomaliesHintCopyTests
{
    private static string ReadGui(string relative) =>
        File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "NetworkDiagnostic.GUI", relative));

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

    private static IEnumerable<string> HintProse(string file)
    {
        var xaml = ReadGui(Path.Combine("Themes", file));
        foreach (Match m in Regex.Matches(xaml,
            "<sys:String x:Key=\"Str\\.Hint\\.(IspOutage|LocalGatewayProblem|DnsProblem|TargetSpecific|WifiOrLanSuspect)\">([^<]*)</sys:String>"))
            yield return m.Groups[2].Value;
    }

    [Fact]
    public void English_hint_prose_does_not_repeat_the_prefix_hedge()
    {
        var prose = HintProse("Strings.en.xaml").ToList();
        Assert.Equal(5, prose.Count);
        Assert.All(prose, p => Assert.False(p.StartsWith("Likely", StringComparison.Ordinal),
            "prose repeats the 'Likely cause:' prefix hedge: " + p));
    }

    [Fact]
    public void Persian_hint_prose_does_not_repeat_the_prefix_hedge()
    {
        var prose = HintProse("Strings.fa.xaml").ToList();
        Assert.Equal(5, prose.Count);
        Assert.All(prose, p => Assert.False(p.StartsWith("احتمالاً", StringComparison.Ordinal),
            "prose repeats the prefix hedge: " + p));
    }

    [Fact]
    public void Monitoring_page_hides_the_hint_when_there_are_no_active_anomalies()
    {
        var xaml = ReadGui(Path.Combine("Controls", "MonitoringPage.xaml"));
        var hintAt = xaml.IndexOf("RootCauseHintText", StringComparison.Ordinal);
        Assert.True(hintAt >= 0, "hint binding not found");
        var window = xaml.Substring(hintAt, Math.Min(1200, xaml.Length - hintAt));
        Assert.Contains("HasNoActiveAnomalies", window);
        Assert.Contains("Collapsed", window);
    }
}
