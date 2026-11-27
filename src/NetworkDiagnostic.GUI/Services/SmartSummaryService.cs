using System.Globalization;
using System.IO;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Infrastructure.Repositories;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Weekly local smart summary (v2.9.0, Part B item 9): gathers the last
/// 7 days of notable events, learned baselines and outages from the
/// local database, builds the pure <see cref="WeeklySmartSummary"/>
/// roll-up and writes it as a text file into a fresh Exports/Reports
/// run folder. Generation happens on demand (Reports section button)
/// and automatically in the background when the last generation is
/// older than the window (deferred startup). Local only — no network.
/// </summary>
public sealed class SmartSummaryService(
    EventRepository events,
    IBaselineSource baselines,
    IHistoryQuerySource history,
    ISettingsService settings)
{
    /// <summary>Generates the summary now; returns the written file path.</summary>
    public async Task<string> GenerateAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var from = now - WeeklySmartSummary.Window;
        var warnings = await events.QueryAsync(from, now, nameof(EventSeverity.Warning), null, null, 2000);
        var criticals = await events.QueryAsync(from, now, nameof(EventSeverity.Critical), null, null, 2000);
        var inputs = warnings.Concat(criticals)
            .Select(e => new SmartSummaryEvent(e.Target, e.Category.ToString(),
                e.Severity.ToString(), e.Message, e.Timestamp))
            .ToList();
        var baselineList = await baselines.GetBaselinesAsync(from, now, minSamples: 30, ct);
        var outages = await history.GetOutagesAsync(from, now, ct);
        var report = WeeklySmartSummary.Build(now, inputs, baselineList, outages);

        var run = OutputPaths.NewRunFolder(configuredRoot: settings.Current.ReportDirectory);
        var dir = OutputPaths.EnsureSection(run, ExportSection.Reports);
        var path = Path.Combine(dir,
            $"WeeklySmartSummary-{now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.txt");
        await File.WriteAllTextAsync(path, report.RenderText(), ct);
        OutputPaths.WriteRunManifest(run, "Weekly smart summary (Reports section)", AppVersion.Value);

        settings.Current.LastSmartSummaryUtc = now;
        settings.Save(settings.Current);
        return path;
    }

    /// <summary>Background path: generates only when due (never
    /// generated, or the stamp is older than the window). Returns the
    /// path when a summary was written, else null.</summary>
    public async Task<string?> GenerateIfDueAsync(CancellationToken ct = default)
    {
        var last = settings.Current.LastSmartSummaryUtc;
        if (last is { } stamp && DateTimeOffset.UtcNow - stamp < WeeklySmartSummary.Window)
            return null;
        return await GenerateAsync(ct);
    }
}
