using System.Globalization;
using System.Text;

namespace NetworkDiagnostic.Analytics;

/// <summary>One notable stored event feeding the weekly summary
/// (warnings and criticals — anomaly records are stored as network
/// events, so they arrive through this shape).</summary>
public sealed record SmartSummaryEvent(
    string Target, string Category, string Severity, string Message, DateTimeOffset At);

/// <summary>One target's roll-up inside the weekly summary.</summary>
public sealed record SmartSummaryTargetLine(string Target, int EventCount, int CriticalCount);

/// <summary>
/// The weekly local smart summary (v2.9.0, Part B item 9): a pure
/// roll-up of the last 7 days — notable events (top targets, top
/// repeated messages), learned baselines per target, and recorded
/// outages — rendered as plain text for the Exports/Reports section.
/// Everything is computed locally from the user's own database;
/// nothing leaves the machine.
/// </summary>
public sealed record SmartSummaryReport(
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd,
    int TotalEvents,
    int CriticalEvents,
    IReadOnlyList<SmartSummaryTargetLine> TopTargets,
    IReadOnlyList<(string Message, int Count)> TopMessages,
    IReadOnlyList<TargetBaseline> Baselines,
    IReadOnlyList<OutageInterval> Outages)
{
    /// <summary>Renders the summary as a self-contained text document.</summary>
    public string RenderText()
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("Weekly smart summary");
        sb.AppendLine(string.Create(inv, $"Window: {WindowStart:yyyy-MM-dd} to {WindowEnd:yyyy-MM-dd} (local data only)"));
        sb.AppendLine();
        sb.AppendLine(string.Create(inv, $"Notable events (warnings + criticals): {TotalEvents} ({CriticalEvents} critical)"));
        if (TopTargets.Count == 0)
        {
            sb.AppendLine("No notable events were recorded this week.");
        }
        else
        {
            sb.AppendLine("Top targets:");
            foreach (var line in TopTargets)
                sb.AppendLine(string.Create(inv, $"  - {line.Target}: {line.EventCount} events, {line.CriticalCount} critical"));
            sb.AppendLine("Most repeated events:");
            foreach (var (message, count) in TopMessages)
                sb.AppendLine(string.Create(inv, $"  - ({count}x) {message}"));
        }
        sb.AppendLine();
        sb.AppendLine("Learned baselines:");
        var anyBaseline = false;
        foreach (var baseline in Baselines)
        {
            foreach (var (metric, stats) in baseline.Metrics)
            {
                if (!stats.IsSufficient) continue;
                anyBaseline = true;
                sb.AppendLine(string.Create(inv,
                    $"  - {baseline.Target} {metric}: mean {stats.Mean:0.0}, p95 {stats.P95:0.0} ({stats.SampleCount} samples)"));
            }
        }
        if (!anyBaseline) sb.AppendLine("  (not enough history yet to learn baselines)");
        sb.AppendLine();
        sb.AppendLine(string.Create(inv, $"Outages recorded: {Outages.Count}"));
        foreach (var outage in Outages.Take(10))
        {
            sb.AppendLine(outage.Duration is { } duration
                ? string.Create(inv, $"  - {outage.StartedAt:yyyy-MM-dd HH:mm} for {duration.TotalMinutes:0} min")
                : string.Create(inv, $"  - {outage.StartedAt:yyyy-MM-dd HH:mm} (still open at generation time)"));
        }
        return sb.ToString();
    }
}

/// <summary>Builds <see cref="SmartSummaryReport"/> from raw inputs.
/// Pure and deterministic — unit-tested without a database.</summary>
public static class WeeklySmartSummary
{
    /// <summary>The summary window length.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(7);

    public static SmartSummaryReport Build(
        DateTimeOffset now,
        IReadOnlyList<SmartSummaryEvent> events,
        IReadOnlyList<TargetBaseline> baselines,
        IReadOnlyList<OutageInterval> outages)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(baselines);
        ArgumentNullException.ThrowIfNull(outages);
        var start = now - Window;
        var inWindow = events.Where(e => e.At >= start && e.At <= now).ToList();
        var topTargets = inWindow
            .GroupBy(e => e.Target, StringComparer.OrdinalIgnoreCase)
            .Select(g => new SmartSummaryTargetLine(
                g.Key, g.Count(), g.Count(e => e.Severity == "Critical")))
            .OrderByDescending(l => l.EventCount)
            .ThenByDescending(l => l.CriticalCount)
            .ThenBy(l => l.Target, StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToList();
        var topMessages = inWindow
            .GroupBy(e => e.Message, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, g.Count()))
            .OrderByDescending(x => x.Item2)
            .ThenBy(x => x.Item1, StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToList();
        return new SmartSummaryReport(
            start, now,
            inWindow.Count,
            inWindow.Count(e => e.Severity == "Critical"),
            topTargets, topMessages,
            baselines,
            outages.Where(o => o.StartedAt >= start && o.StartedAt <= now)
                .OrderBy(o => o.StartedAt).ToList());
    }
}
