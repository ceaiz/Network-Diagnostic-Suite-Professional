using System.Globalization;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Analytics;

/// <summary>The kinds of deviation <see cref="AnomalyDetector"/> can flag (v2.6.0, Phase 2).</summary>
public enum AnomalyKind
{
    SustainedLatencyElevation,
    JitterElevation,
    LossBurst,
    DnsSlowdown,
    ThroughputCollapse
}

/// <summary>Anomaly severity; maps 1:1 onto <see cref="EventSeverity.Warning"/>/<see cref="EventSeverity.Critical"/>
/// when an anomaly is recorded as a network event.</summary>
public enum AnomalySeverity { Warning, Critical }

/// <summary>One live probe round fed to <see cref="AnomalyDetector"/>. Any metric may be
/// null (not measured this round); a null metric neither advances nor resets that
/// metric's persistence counter — the round is simply silent for that metric.</summary>
public sealed record AnomalySample(
    string Target, DateTimeOffset Timestamp,
    double? LatencyMs = null, double? JitterMs = null, double? LossPercent = null,
    double? DnsMs = null, double? DownloadMbps = null);

/// <summary>
/// A typed anomaly: what deviated, how badly, the observed value versus the
/// learned baseline (mean and the threshold that was crossed), and the
/// interval it spans. A record is emitted when the anomaly OPENS
/// (<see cref="EndedAt"/> null, <see cref="IsActive"/> true) and again when it
/// CLOSES on recovery (<see cref="EndedAt"/> set). This is the structured
/// surface the GUI renders/localizes; prose is derived from it, never stored
/// as the only representation.
/// </summary>
public sealed record AnomalyRecord(
    string Target, AnomalyKind Kind, AnomalySeverity Severity,
    double ObservedValue, double BaselineMean, double Threshold,
    DateTimeOffset StartedAt, DateTimeOffset? EndedAt)
{
    public bool IsActive => EndedAt is null;
    public TimeSpan? Duration => EndedAt is { } end ? end - StartedAt : null;
}

/// <summary>
/// Threshold/persistence configuration for <see cref="AnomalyDetector"/>.
/// Thresholds are DERIVED from the learned baseline spread — warning at
/// mean + <see cref="WarningSigma"/>·σ, critical at mean + <see cref="CriticalSigma"/>·σ —
/// never from fixed magic numbers alone. Two guards keep a near-zero σ (a very
/// stable baseline) from making trivial wiggles anomalous: the observed value
/// must also exceed mean × <see cref="MinElevationRatio"/> (for elevation kinds)
/// and clear an absolute floor step (<see cref="LossFloorPoints"/> percentage
/// points for loss, <see cref="DnsFloorMs"/> ms for DNS). Throughput collapse
/// is the mirror image: observed below mean − k·σ AND below
/// mean × <see cref="ThroughputCollapseRatio"/>.
/// </summary>
public sealed record AnomalyOptions
{
    public double WarningSigma { get; init; } = 2.0;
    public double CriticalSigma { get; init; } = 3.5;
    public double MinElevationRatio { get; init; } = 1.5;
    public double LossFloorPoints { get; init; } = 5.0;
    public double DnsFloorMs { get; init; } = 200.0;
    public double ThroughputCollapseRatio { get; init; } = 0.6;
    /// <summary>Consecutive breaching rounds required before latency/jitter anomalies open.
    /// This persistence rule is what keeps a single spike from becoming an anomaly.</summary>
    public int LatencyPersistenceRounds { get; init; } = 3;
    public int DnsPersistenceRounds { get; init; } = 2;
    /// <summary>Rounds for a loss burst: one critical-level round, or this many warning-level rounds.</summary>
    public int LossPersistenceRounds { get; init; } = 2;
    public int ThroughputPersistenceRounds { get; init; } = 2;
}

/// <summary>
/// Stateful anomaly evaluator (v2.6.0, Phase 2). Feed it one
/// <see cref="AnomalySample"/> per probe round together with the target's
/// learned <see cref="TargetBaseline"/>; it returns the anomaly records that
/// OPENED or CLOSED on that round (usually empty). Rules per kind:
///  - Latency/Jitter: observed above mean + k·σ (and above mean × ratio) for
///    N consecutive rounds → opens; severity is Critical when the critical
///    threshold is crossed on the opening round, else Warning. A single
///    spike never opens anything.
///  - Loss: a burst — one round above the critical threshold, or N rounds
///    above the warning threshold.
///  - DNS: slowdown above mean + k·σ (with an absolute floor) for N rounds.
///  - Throughput: download below mean − k·σ and below ratio × mean for N rounds.
/// An open anomaly closes on the first round whose value is back under the
/// warning threshold. Baselines marked insufficient (cold start) produce no
/// anomalies at all — the detector stays silent rather than guessing.
/// Thread-safe: all state sits behind one lock.
/// </summary>
public sealed class AnomalyDetector
{
    private sealed class KindState
    {
        public int ConsecutiveBreaches;
        public AnomalyRecord? Active;
        public double PeakObserved;
        public DateTimeOffset FirstBreachAt;
    }

    private readonly AnomalyOptions _options;
    private readonly object _sync = new();
    private readonly Dictionary<string, KindState> _states = new(StringComparer.Ordinal);

    public AnomalyDetector(AnomalyOptions? options = null) => _options = options ?? new AnomalyOptions();

    /// <summary>Raised for every record <see cref="Evaluate"/> returns (opened or closed),
    /// for hosts that prefer an event seam over inspecting return values.</summary>
    public event EventHandler<AnomalyRecord>? AnomalyChanged;

    /// <summary>Currently open anomalies (snapshot).</summary>
    public IReadOnlyList<AnomalyRecord> ActiveAnomalies
    {
        get
        {
            lock (_sync)
            {
                return _states.Values.Where(s => s.Active is not null).Select(s => s.Active!).ToArray();
            }
        }
    }

    public IReadOnlyList<AnomalyRecord> Evaluate(AnomalySample sample, TargetBaseline? baseline)
    {
        ArgumentNullException.ThrowIfNull(sample);
        var emitted = new List<AnomalyRecord>();
        if (baseline is null || string.IsNullOrWhiteSpace(sample.Target)) return emitted;
        lock (_sync)
        {
            EvaluateElevation(emitted, sample, baseline, AnomalyKind.SustainedLatencyElevation,
                BaselineMetric.LatencyMs, sample.LatencyMs, _options.LatencyPersistenceRounds, floorStep: 0);
            EvaluateElevation(emitted, sample, baseline, AnomalyKind.JitterElevation,
                BaselineMetric.JitterMs, sample.JitterMs, _options.LatencyPersistenceRounds, floorStep: 0);
            EvaluateElevation(emitted, sample, baseline, AnomalyKind.LossBurst,
                BaselineMetric.PacketLossPercent, sample.LossPercent, _options.LossPersistenceRounds,
                floorStep: _options.LossFloorPoints);
            EvaluateElevation(emitted, sample, baseline, AnomalyKind.DnsSlowdown,
                BaselineMetric.DnsMs, sample.DnsMs, _options.DnsPersistenceRounds, floorStep: _options.DnsFloorMs);
            EvaluateCollapse(emitted, sample, baseline, sample.DownloadMbps);
        }
        foreach (var record in emitted)
        {
            try { AnomalyChanged?.Invoke(this, record); }
            catch { /* a faulting subscriber must not break evaluation */ }
        }
        return emitted;
    }

    private void EvaluateElevation(List<AnomalyRecord> emitted, AnomalySample sample, TargetBaseline baseline,
        AnomalyKind kind, BaselineMetric metric, double? observed, int persistenceRounds, double floorStep)
    {
        if (observed is not { } value) return;
        var stats = baseline.Get(metric);
        if (stats is null || !stats.IsSufficient) return;
        var warningThreshold = Math.Max(stats.UpperThreshold(_options.WarningSigma), stats.Mean + floorStep);
        if (kind is AnomalyKind.SustainedLatencyElevation or AnomalyKind.JitterElevation)
            warningThreshold = Math.Max(warningThreshold, stats.Mean * _options.MinElevationRatio);
        var criticalThreshold = Math.Max(stats.UpperThreshold(_options.CriticalSigma), warningThreshold + floorStep);
        var state = StateFor(sample.Target, kind);

        if (value > warningThreshold)
        {
            if (state.ConsecutiveBreaches == 0) state.FirstBreachAt = sample.Timestamp;
            state.ConsecutiveBreaches++;
            state.PeakObserved = Math.Max(state.PeakObserved, value);
            if (state.Active is null)
            {
                // Loss bursts open on a single critical round; every other kind
                // must persist for its configured number of rounds.
                var opensNow = state.ConsecutiveBreaches >= Math.Max(1, persistenceRounds)
                    || (kind == AnomalyKind.LossBurst && value > criticalThreshold);
                if (opensNow)
                {
                    var severity = value > criticalThreshold ? AnomalySeverity.Critical : AnomalySeverity.Warning;
                    var threshold = severity == AnomalySeverity.Critical ? criticalThreshold : warningThreshold;
                    var record = new AnomalyRecord(sample.Target, kind, severity, value, stats.Mean,
                        threshold, state.FirstBreachAt, null);
                    state.Active = record;
                    emitted.Add(record);
                }
            }
            else if (state.Active.Severity == AnomalySeverity.Warning && value > criticalThreshold)
            {
                // Escalation replaces the open record so consumers see one anomaly per kind.
                var escalated = state.Active with
                {
                    Severity = AnomalySeverity.Critical,
                    ObservedValue = state.PeakObserved,
                    Threshold = criticalThreshold
                };
                state.Active = escalated;
                emitted.Add(escalated);
            }
        }
        else
        {
            state.ConsecutiveBreaches = 0;
            if (state.Active is { } active)
            {
                state.Active = null;
                // v2.9.0 (Part C, finding 24): PeakObserved was tracked
                // but never read — the closing record kept the OPENING
                // value, which the recovery message then reported as the
                // "peak". Stamp the real peak before resetting it.
                emitted.Add(active with
                {
                    EndedAt = sample.Timestamp,
                    ObservedValue = Math.Max(active.ObservedValue, state.PeakObserved)
                });
            }
            state.PeakObserved = 0;
        }
    }

    private void EvaluateCollapse(List<AnomalyRecord> emitted, AnomalySample sample, TargetBaseline baseline, double? observed)
    {
        if (observed is not { } value) return;
        var stats = baseline.Get(BaselineMetric.ThroughputDownloadMbps);
        if (stats is null || !stats.IsSufficient || stats.Mean <= 0) return;
        var warningThreshold = Math.Min(stats.LowerThreshold(_options.WarningSigma), stats.Mean * _options.ThroughputCollapseRatio);
        var criticalThreshold = Math.Min(stats.LowerThreshold(_options.CriticalSigma), stats.Mean * (_options.ThroughputCollapseRatio / 2));
        var state = StateFor(sample.Target, AnomalyKind.ThroughputCollapse);
        if (value < warningThreshold)
        {
            if (state.ConsecutiveBreaches == 0) state.FirstBreachAt = sample.Timestamp;
            state.ConsecutiveBreaches++;
            // Finding 24: for a collapse the "peak" is the LOWEST value
            // seen (the worst point of the collapse).
            state.PeakObserved = state.ConsecutiveBreaches == 1
                ? value
                : Math.Min(state.PeakObserved, value);
            if (state.Active is null && state.ConsecutiveBreaches >= Math.Max(1, _options.ThroughputPersistenceRounds))
            {
                var severity = value < criticalThreshold ? AnomalySeverity.Critical : AnomalySeverity.Warning;
                var record = new AnomalyRecord(sample.Target, AnomalyKind.ThroughputCollapse, severity,
                    value, stats.Mean, severity == AnomalySeverity.Critical ? criticalThreshold : warningThreshold,
                    state.FirstBreachAt, null);
                state.Active = record;
                emitted.Add(record);
            }
        }
        else
        {
            state.ConsecutiveBreaches = 0;
            if (state.Active is { } active)
            {
                state.Active = null;
                emitted.Add(active with
                {
                    EndedAt = sample.Timestamp,
                    ObservedValue = state.PeakObserved > 0
                        ? Math.Min(active.ObservedValue, state.PeakObserved)
                        : active.ObservedValue
                });
            }
            state.PeakObserved = 0;
        }
    }

    private KindState StateFor(string target, AnomalyKind kind)
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"{target.Trim()}|{kind}");
        if (!_states.TryGetValue(key, out var state))
            _states[key] = state = new KindState();
        return state;
    }

    /// <summary>Drops all state (monitor restart): open anomalies are abandoned, not closed.</summary>
    public void Reset()
    {
        lock (_sync) { _states.Clear(); }
    }
}

/// <summary>
/// Converts an <see cref="AnomalyRecord"/> into the <see cref="NetworkEvent"/>
/// shape the rest of the app already records/displays. The Message follows the
/// existing event pattern (short English sentence, invariant-culture numbers —
/// the same style as <c>AlertRules</c>/<c>OutageCorrelator</c>), while the
/// Evidence carries the structured kind + values in an invariant
/// <c>key=value;</c> form so the GUI can re-render/localize from data instead
/// of parsing prose: <c>anomaly=&lt;Kind&gt;; observed=…; baselineMean=…; threshold=…</c>.
/// Recovery records (EndedAt set) are recorded at Informational severity.
/// </summary>
public static class AnomalyEventFactory
{
    public static NetworkEvent ToNetworkEvent(AnomalyRecord record, long? sessionId = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        var category = record.Kind switch
        {
            AnomalyKind.SustainedLatencyElevation => EventCategory.Latency,
            AnomalyKind.JitterElevation => EventCategory.Jitter,
            AnomalyKind.LossBurst => EventCategory.PacketLoss,
            AnomalyKind.DnsSlowdown => EventCategory.Dns,
            AnomalyKind.ThroughputCollapse => EventCategory.Bandwidth,
            _ => EventCategory.Connectivity
        };
        var unit = record.Kind == AnomalyKind.LossBurst ? "%"
            : record.Kind == AnomalyKind.ThroughputCollapse ? " Mbps" : " ms";
        var evidence = string.Create(CultureInfo.InvariantCulture,
            $"anomaly={record.Kind}; observed={record.ObservedValue:F1}; baselineMean={record.BaselineMean:F1}; threshold={record.Threshold:F1}");
        if (record.IsActive)
        {
            var message = string.Create(CultureInfo.InvariantCulture,
                $"Anomaly {record.Kind} on {record.Target}: observed {record.ObservedValue:F1}{unit} vs baseline mean {record.BaselineMean:F1}{unit} (threshold {record.Threshold:F1}{unit}).");
            var severity = record.Severity == AnomalySeverity.Critical ? EventSeverity.Critical : EventSeverity.Warning;
            return new NetworkEvent(record.StartedAt, category, severity, record.Target, message, evidence, sessionId);
        }
        var recovered = string.Create(CultureInfo.InvariantCulture,
            $"Anomaly {record.Kind} on {record.Target} recovered after {(record.Duration?.TotalMinutes ?? 0):F1} min (peak observed {record.ObservedValue:F1}{unit} vs baseline mean {record.BaselineMean:F1}{unit}).");
        return new NetworkEvent(record.EndedAt ?? record.StartedAt, category, EventSeverity.Informational,
            record.Target, recovered, evidence, sessionId);
    }
}
