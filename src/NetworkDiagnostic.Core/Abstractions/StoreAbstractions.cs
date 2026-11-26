using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Core.Abstractions;

/// <summary>Input bundle for analytics: everything measured in one diagnostic or monitoring window.</summary>
public sealed record SessionAnalysisInput(
    IReadOnlyList<PingResult> PingResults,
    IReadOnlyList<DnsAnswer> DnsResults,
    IReadOnlyList<TracerouteResult> Traceroutes,
    IReadOnlyList<HttpProbeResultModel> HttpResults,
    IReadOnlyList<MonitorSampleModel> MonitorSamples,
    BandwidthResultModel? Bandwidth,
    NetworkInventory? Inventory,
    IReadOnlyList<double> HistoricalInternetLatencyMs);

public sealed record Finding(
    EventSeverity Severity, string Title, string Evidence, string PossibleCause,
    double ConfidencePercent, string Recommendation);

public sealed record QualityComponentScore(string Name, double Score, double Weight, double NormalizedWeight, string Formula);

public sealed record ScoringWeights(
    double Latency = 0.24, double PacketLoss = 0.24, double Jitter = 0.14,
    double Stability = 0.12, double Dns = 0.12, double Connectivity = 0.14)
{
    public static ScoringWeights Normalized(ScoringWeights w)
    {
        var total = w.Latency + w.PacketLoss + w.Jitter + w.Stability + w.Dns + w.Connectivity;
        if (total <= 0) return new ScoringWeights(1, 1, 1, 1, 1, 1);
        return new ScoringWeights(w.Latency / total, w.PacketLoss / total, w.Jitter / total,
            w.Stability / total, w.Dns / total, w.Connectivity / total);
    }
}

public interface IQualityScorer
{
    (int Score, IReadOnlyList<QualityComponentScore> Components) Score(SessionAnalysisInput input, ScoringWeights weights);
}

public interface IEventRecorder
{
    Task RecordAsync(NetworkEvent e);
    event EventHandler<NetworkEvent>? EventRecorded;
}

public sealed record SessionFilter(string? SearchText, string? Type, DateTimeOffset? From, DateTimeOffset? To, int Limit = 200);

/// <summary>Persistence surface used by the monitoring engine (implemented by Infrastructure).</summary>
public interface IMeasurementPersistence
{
    Task SaveMonitorSampleAsync(long sessionId, MonitorSampleModel sample);

    /// <summary>Saves a batch of samples, ideally in a single transaction. The default
    /// implementation writes one sample at a time, so existing implementations (including
    /// test fakes) keep compiling unchanged; the Infrastructure writer already provides
    /// the single-transaction batch.</summary>
    async Task SaveSamplesAsync(long sessionId, IEnumerable<MonitorSampleModel> samples)
    {
        foreach (var sample in samples)
            await SaveMonitorSampleAsync(sessionId, sample);
    }
}

/// <summary>One persisted per-probe latency sample of one multi-target
/// target (v2.8.0, item 6 follow-through). <see cref="LatencyMs"/> is null
/// when the probe did not produce a latency (target down / probe error);
/// <see cref="Reachable"/> records the probe outcome itself.</summary>
public sealed record MultiTargetSamplePoint(DateTimeOffset Timestamp, double? LatencyMs, bool Reachable);

/// <summary>All persisted samples of one multi-target target, oldest first —
/// the exact shape the desktop overlay chart and the web multi-target grid
/// plot (v2.8.0, item 6).</summary>
public sealed record MultiTargetSampleSeries(string Name, string Host,
    IReadOnlyList<MultiTargetSamplePoint> Points);

/// <summary>
/// Persistence for per-target multi-target latency samples (v2.8.0, item 6
/// follow-through). Before v2.8.0 the multi-target monitor persisted only
/// alert EVENTS; per-probe latency lived solely in the in-memory tracker,
/// so no chart surface (desktop history/overlay, web grid) could ever plot
/// multi-target latency history. Implementations must be safe to call from
/// the monitor's probe loop; failures are surfaced by the caller through
/// its Faulted event, never swallowed here.
/// </summary>
public interface IMultiTargetSampleStore
{
    Task RecordAsync(string name, string host, DateTimeOffset timestamp, double? latencyMs, bool reachable);

    /// <summary>Samples at or after <paramref name="from"/> (all history when
    /// null), grouped per target (identity = name + host), oldest first,
    /// capped at <paramref name="maxPointsPerTarget"/> most recent points
    /// per target. This is the exact query both chart surfaces use.</summary>
    Task<IReadOnlyList<MultiTargetSampleSeries>> QueryAsync(DateTimeOffset? from, int maxPointsPerTarget = 2000);
}

public interface ISettingsService
{
    Options.AppSettings Current { get; }
    string SettingsFilePath { get; }
    event EventHandler<Options.AppSettings>? SettingsChanged;
    Options.AppSettings Load();
    (bool Valid, string Error) Save(Options.AppSettings settings);
    Options.AppSettings Reset();
}

public interface ISessionStore
{
    Task<long> CreateSessionAsync(string name, string type, string? notes);
    Task CompleteSessionAsync(long sessionId, int? qualityScore, string? notes);

    /// <summary>
    /// v2.3.0 (Task 2a): closes EVERY session that is still open (ended_at IS NULL) —
    /// EndedAt becomes its last sample/event timestamp (StartedAt when it has neither),
    /// the quality score is computed from the stored data, and when
    /// <paramref name="markRecovered"/> is set a "[Recovered]" marker is appended to the
    /// notes (used by startup crash recovery; a normal app-exit close passes false).
    /// Already-closed sessions are never touched, so the call is idempotent.
    /// Returns how many sessions were closed. The default implementation is a no-op so
    /// lightweight test fakes keep compiling; the real store overrides it.
    /// </summary>
    Task<int> CloseOpenSessionsAsync(bool markRecovered) => Task.FromResult(0);
    Task<IReadOnlyList<SessionSummary>> ListSessionsAsync(SessionFilter filter);
    Task<SessionDetail?> GetSessionDetailAsync(long sessionId);
    Task DeleteSessionsAsync(IReadOnlyList<long> sessionIds);
    Task<int> PurgeOlderThanAsync(DateTimeOffset cutoff);
    Task<string> ExportSessionAsync(long sessionId, string filePath);
    Task<long> ImportSessionAsync(string filePath);
    Task<string> BackupDatabaseAsync(string destinationPath);
}

public sealed record AppSettingsSnapshot(
    string Theme, int PingCount, int PingTimeoutMs, int PingIntervalMs, int TraceMaxHops,
    int DnsTimeoutMs, int HttpTimeoutMs, int MonitorIntervalSeconds, int BandwidthMb,
    IReadOnlyList<string> DnsResolvers, double LatencyWarningMs, double LatencyCriticalMs,
    double LossWarningPercent, double LossCriticalPercent, double JitterWarningMs,
    int CertExpiryWarningDays, bool EnableDemoData, string ReportDirectory);
