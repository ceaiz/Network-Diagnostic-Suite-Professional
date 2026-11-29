using System.Text.RegularExpressions;
using Xunit;

namespace GuiAssetTests;

/// <summary>
/// v3.0.0 §3.5 regression gate (owner ruling 2026-11-29, bounded
/// protected-code exception): the "Destination enrichment exceeded
/// 10 s" warning must fire ONCE per timeout episode, not once per
/// chart tick. The tick path itself is private and driven by a live
/// capture pipeline behind a real 10 s guard, so — like the other
/// asset gates — this test pins the invariant in the shipped
/// source: exactly one emission site, guarded by the latch, with
/// the latch reset on the success path. Reverting to a per-tick
/// emission fails this test.
/// </summary>
public sealed class EnrichmentTimeoutWarningTests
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

    private static string ViewModelSource() => File.ReadAllText(Path.Combine(
        FindRepoRoot(), "src", "NetworkDiagnostic.GUI", "ViewModels", "TrafficInspectorViewModel.cs"));

    [Fact]
    public void Enrichment_timeout_warning_is_emitted_once_behind_the_latch()
    {
        var source = ViewModelSource();

        // Exactly one emission of the timeout message in the file.
        var emissions = Regex.Count(source, Regex.Escape("Destination enrichment exceeded 10 s"));
        Assert.Equal(1, emissions);

        // The latch field exists…
        Assert.Contains("private bool _enrichmentTimeoutWarned;", source);

        // …the emission is guarded by it (guard first, latch set,
        // then the Add — in that order, inside the TimeoutException
        // catch)…
        var guard = source.IndexOf("if (!_enrichmentTimeoutWarned)", StringComparison.Ordinal);
        var latchSet = source.IndexOf("_enrichmentTimeoutWarned = true;", StringComparison.Ordinal);
        var emit = source.IndexOf("Destination enrichment exceeded 10 s", StringComparison.Ordinal);
        Assert.True(guard >= 0, "warn-once guard not found");
        Assert.True(latchSet > guard, "latch must be set inside the guard, before emitting");
        Assert.True(emit > latchSet, "the single emission must sit inside the guard");

        // …and the latch resets when an enrichment completes within
        // the guard, so a later distinct episode warns again.
        var awaitSite = source.IndexOf("WaitAsync(TimeSpan.FromSeconds(10))", StringComparison.Ordinal);
        var reset = source.IndexOf("_enrichmentTimeoutWarned = false;", StringComparison.Ordinal);
        Assert.True(awaitSite >= 0, "the 10 s enrichment guard must remain as it was");
        Assert.True(reset > awaitSite, "latch reset must follow the guarded await (success path)");
    }
}
