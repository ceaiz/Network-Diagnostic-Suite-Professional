using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Monitoring;

/// <summary>
/// Builds the <see cref="SessionAnalysisInput"/> for the shell's global
/// network health bar (v2.7.0, Phase 2) out of the live signals the GUI host
/// already has. The bar's score is produced by the one and only
/// <see cref="IQualityScorer"/> — this builder only assembles its input;
/// there is deliberately no second scoring formula.
///
/// Signal precedence:
/// 1. Recent <see cref="MonitoringEngine"/> samples (the primary source —
///    they carry latency, loss, jitter, DNS and HTTP timings). Only the
///    newest <see cref="MaxEngineSamples"/> are used.
/// 2. When the engine has produced no samples (e.g. only multi-target
///    monitoring is running), the <see cref="TargetStatusTracker"/>
///    snapshots are converted one-to-one into <see cref="MonitorSampleModel"/>
///    entries (see <see cref="ToSample"/>). Snapshots that were never probed
///    (LastCheckedUtc null) carry no information and are skipped.
/// Returns null when neither source has any data, so the caller can show
/// the honest "No data" state instead of scoring an empty input (the
/// scorer would otherwise report a meaningless mid-range default).
/// </summary>
public static class NetworkHealthInputBuilder
{
    /// <summary>How many of the newest engine samples feed the score. The
    /// scorer reads the latest sample for latency/loss/jitter and the whole
    /// window for connectivity, so 120 samples (≈10 min at the 5 s default
    /// interval) is ample and keeps evaluation O(1)-ish.</summary>
    public const int MaxEngineSamples = 120;

    public static SessionAnalysisInput? Build(
        IReadOnlyList<MonitorSampleModel> engineSamples,
        IReadOnlyList<TargetStatusSnapshot> targetSnapshots)
    {
        if (engineSamples.Count > 0)
        {
            var window = engineSamples.Count <= MaxEngineSamples
                ? engineSamples
                : engineSamples.Skip(engineSamples.Count - MaxEngineSamples).ToList();
            return new SessionAnalysisInput([], [], [], [], window, null, null, []);
        }

        var converted = targetSnapshots
            .Where(s => s.LastCheckedUtc is not null)
            .Select(ToSample)
            .OrderBy(s => s.Timestamp)
            .ToList();
        return converted.Count == 0
            ? null
            : new SessionAnalysisInput([], [], [], [], converted, null, null, []);
    }

    /// <summary>Converts one tracker snapshot into the monitor-sample shape
    /// the scorer understands: the target's last latency becomes the
    /// Internet latency and its up/down status becomes InternetUp. Loss,
    /// jitter, DNS and HTTP have no tracker equivalent and stay null, so
    /// those scorer components simply drop out (weights renormalize).</summary>
    public static MonitorSampleModel ToSample(TargetStatusSnapshot snapshot) => new(
        snapshot.LastCheckedUtc ?? DateTimeOffset.UtcNow,
        GatewayMs: null,
        InternetMs: snapshot.LastLatencyMs,
        LossPercent: null,
        JitterMs: null,
        DnsMs: null,
        HttpMs: null,
        GatewayUp: false,
        InternetUp: snapshot.Status != TargetStatus.Down,
        DnsOk: false,
        HttpOk: false);
}
