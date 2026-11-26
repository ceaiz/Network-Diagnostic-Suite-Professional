using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Scoring;
using NetworkDiagnostic.Core.Validation;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Monitoring;

public enum MonitoringState { Stopped, Running, Paused }

/// <summary>The external probe targets used by the monitoring loop. Configurable in AppSettings.</summary>
public sealed record ProbeTargets
{
    public string InternetHost { get; init; } = "1.1.1.1";
    public string DnsName { get; init; } = "cloudflare.com";
    public string HttpUrl { get; init; } = "https://www.cloudflare.com";

    public static ProbeTargets Defaults { get; } = new();

    /// <summary>Returns the given targets with every invalid value replaced by the default,
    /// so a malformed setting can never break the monitoring loop.</summary>
    public static ProbeTargets Normalized(ProbeTargets? targets)
    {
        if (targets is null) return Defaults;
        var internet = targets.InternetHost?.Trim();
        if (string.IsNullOrEmpty(internet) || InputValidator.ValidateHost(internet) is not { Valid: true })
            internet = Defaults.InternetHost;
        var dns = targets.DnsName?.Trim();
        if (string.IsNullOrEmpty(dns) || InputValidator.ValidateHost(dns) is not { Valid: true })
            dns = Defaults.DnsName;
        var http = targets.HttpUrl?.Trim();
        if (string.IsNullOrEmpty(http) || !Uri.TryCreate(http, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
            http = Defaults.HttpUrl;
        return new ProbeTargets { InternetHost = internet, DnsName = dns, HttpUrl = http };
    }
}

/// <summary>Pure threshold evaluation. Returns the alerts a sample should raise.</summary>
public static class AlertRules
{
    public static IReadOnlyList<NetworkEvent> Evaluate(
        MonitorSampleModel sample, double latencyWarningMs, double lossWarningPercent, double jitterWarningMs,
        bool previousInternetUp, bool previousGatewayUp, double? previousLossPercent,
        double? previousLatencyMs = null, double? previousJitterMs = null)
    {
        var alerts = new List<NetworkEvent>();
        if (previousGatewayUp && !sample.GatewayUp)
            alerts.Add(New(sample.Timestamp, EventCategory.Gateway, EventSeverity.Critical, "gateway", "Gateway became unreachable."));
        if (!previousGatewayUp && sample.GatewayUp)
            alerts.Add(New(sample.Timestamp, EventCategory.Gateway, EventSeverity.Informational, "gateway", "Gateway connectivity restored."));
        if (previousInternetUp && !sample.InternetUp)
            alerts.Add(New(sample.Timestamp, EventCategory.Connectivity, EventSeverity.Critical, "internet", "Internet connectivity lost."));
        if (!previousInternetUp && sample.InternetUp)
            alerts.Add(New(sample.Timestamp, EventCategory.Connectivity, EventSeverity.Informational, "internet", "Internet connectivity restored."));
        if (sample.InternetMs is > 0 && sample.InternetMs >= latencyWarningMs && (previousLatencyMs is null || previousLatencyMs < latencyWarningMs))
            alerts.Add(New(sample.Timestamp, EventCategory.Latency, EventSeverity.Warning, "internet",
                $"Latency {sample.InternetMs:F0} ms crossed the {latencyWarningMs:F0} ms threshold."));
        if (sample.LossPercent is > 0 && sample.LossPercent >= lossWarningPercent && (previousLossPercent is null || previousLossPercent < lossWarningPercent))
            alerts.Add(New(sample.Timestamp, EventCategory.PacketLoss, EventSeverity.Warning, "internet",
                $"Packet loss {sample.LossPercent:F1}% crossed the {lossWarningPercent:F1}% threshold."));
        if (sample.JitterMs is > 0 && sample.JitterMs >= jitterWarningMs && (previousJitterMs is null || previousJitterMs < jitterWarningMs))
            alerts.Add(New(sample.Timestamp, EventCategory.Jitter, EventSeverity.Warning, "internet",
                $"Jitter {sample.JitterMs:F0} ms crossed the {jitterWarningMs:F0} ms threshold."));
        if (!sample.DnsOk && sample.InternetUp)
            alerts.Add(New(sample.Timestamp, EventCategory.Dns, EventSeverity.Warning, "dns",
                "DNS probe failed while Internet reachability was confirmed."));
        return alerts;
    }

    /// <summary>
    /// The conditions breached by this sample right now (v1.9.0), keyed by
    /// "Category|Target" with a representative event for each. Used by the
    /// engine's repeat reminders: a breach that stays active is re-reported
    /// on the configured interval instead of only at the crossing moment.
    /// DNS failures are excluded — they already re-report on every sample.
    /// </summary>
    public static IReadOnlyDictionary<string, NetworkEvent> CurrentBreaches(
        MonitorSampleModel sample, double latencyWarningMs, double lossWarningPercent, double jitterWarningMs)
    {
        var breaches = new Dictionary<string, NetworkEvent>();
        void Add(EventCategory cat, EventSeverity sev, string target, string message) =>
            breaches[cat + "|" + target] = New(sample.Timestamp, cat, sev, target, message);
        if (!sample.GatewayUp)
            Add(EventCategory.Gateway, EventSeverity.Critical, "gateway", "Gateway is unreachable.");
        if (!sample.InternetUp)
            Add(EventCategory.Connectivity, EventSeverity.Critical, "internet", "Internet connectivity is down.");
        if (sample.InternetMs is > 0 && sample.InternetMs >= latencyWarningMs)
            Add(EventCategory.Latency, EventSeverity.Warning, "internet",
                $"Latency {sample.InternetMs:F0} ms is above the {latencyWarningMs:F0} ms threshold.");
        if (sample.LossPercent is > 0 && sample.LossPercent >= lossWarningPercent)
            Add(EventCategory.PacketLoss, EventSeverity.Warning, "internet",
                $"Packet loss {sample.LossPercent:F1}% is above the {lossWarningPercent:F1}% threshold.");
        if (sample.JitterMs is > 0 && sample.JitterMs >= jitterWarningMs)
            Add(EventCategory.Jitter, EventSeverity.Warning, "internet",
                $"Jitter {sample.JitterMs:F0} ms is above the {jitterWarningMs:F0} ms threshold.");
        return breaches;
    }

    private static NetworkEvent New(DateTimeOffset ts, EventCategory cat, EventSeverity sev, string target, string message) =>
        new(ts, cat, sev, target, message, message);
}

/// <summary>
/// Long-running monitor loop. Guarantees a single active loop, supports pause/resume/stop and
/// never blocks the UI (all work is async). Persistence and subscriber calls are fault-isolated:
/// a failing persistence or subscriber call is surfaced through <see cref="Faulted"/> and the
/// loop continues — it never dies silently. Events are raised outside of the internal lock.
/// </summary>
public sealed class MonitoringEngine
{
    private readonly IPingService _ping;
    private readonly IDnsService _dns;
    private readonly IHttpProbeService _http;
    private readonly IEventRecorder _events;
    private readonly IMeasurementPersistence _persister;
    // v2.3.0 (Task 2a): optional session store + scorer so the ENGINE closes its
    // own session when the loop ends. Before this, only MonitoringViewModel.StopAsync
    // completed the session — every other stop path (app exit via App.ExitCleanupAsync,
    // the service host, a dashboard stop that bypassed the view model, an externally
    // cancelled loop) left the session open forever (session_19.json: EndedAt and
    // QualityScore null). Optional so existing constructions/tests are unchanged;
    // both DI hosts register ISessionStore and IQualityScorer.
    private readonly ISessionStore? _sessionStore;
    private readonly IQualityScorer _scorer;
    // v2.6.0 (Phase 2): optional smart-brain anomaly detection. Both are null
    // unless the composition root constructs them, in which case behaviour is
    // exactly as before (existing tests construct the engine without them).
    private readonly AnomalyDetector? _anomalyDetector;
    private readonly IBaselineProvider? _baselineProvider;
    private long _activeSessionId;
    private string? _activeGateway;
    private readonly object _sync = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private volatile bool _paused;
    private ProbeTargets _targets = ProbeTargets.Defaults;

    // Sample write batching: samples accumulate here and are flushed in one
    // transaction every 10 samples, after 5 s at the latest, and when the loop
    // exits. Worst-case durability delay is 5 s; the UI still receives every
    // sample immediately through SampleCollected. Only the loop task touches
    // these fields, so no locking is needed.
    private const int SampleBatchSize = 10;
    private static readonly TimeSpan SampleBatchMaxAge = TimeSpan.FromSeconds(5);
    private readonly List<MonitorSampleModel> _pendingSamples = [];
    private DateTimeOffset _oldestPendingSample = DateTimeOffset.MinValue;

    public MonitoringEngine(IPingService ping, IDnsService dns, IHttpProbeService http,
        IEventRecorder events, IMeasurementPersistence persister,
        ISessionStore? sessionStore = null, IQualityScorer? scorer = null,
        AnomalyDetector? anomalyDetector = null, IBaselineProvider? baselineProvider = null)
    {
        _ping = ping; _dns = dns; _http = http; _events = events; _persister = persister;
        _sessionStore = sessionStore;
        _scorer = scorer ?? new QualityScorer();
        _anomalyDetector = anomalyDetector;
        _baselineProvider = baselineProvider;
    }

    public MonitoringState State { get { lock (_sync) { return _loop is null || _loop.IsCompleted ? MonitoringState.Stopped : _paused ? MonitoringState.Paused : MonitoringState.Running; } } }

    public event EventHandler<MonitorSampleModel>? SampleCollected;
    public event EventHandler<NetworkEvent>? AlertRaised;
    /// <summary>v2.6.0 (Phase 2): raised for every anomaly record the detector opens,
    /// escalates or closes. This is the GUI's alert/display seam for anomalies; the
    /// same records are also recorded as network_events (session history) via the
    /// engine's event recorder. Never raised when no detector was injected.</summary>
    public event EventHandler<AnomalyRecord>? AnomalyRaised;
    public event EventHandler<MonitoringState>? StateChanged;
    /// <summary>Raised when persistence, event recording or a subscriber throws; the loop keeps running.</summary>
    public event EventHandler<Exception>? Faulted;

    /// <summary>
    /// Starts the monitoring loop. The returned task completes as soon as the loop has
    /// been started (it does NOT run for the lifetime of the monitor — awaiting it would
    /// hang the caller until StopAsync). Loop faults are observed internally and surfaced
    /// through <see cref="Faulted"/>/<see cref="StateChanged"/> instead of becoming unobserved tasks.
    /// </summary>
    public Task StartAsync(string? gateway, int intervalSeconds, double latencyWarningMs, double lossWarningPercent,
        double jitterWarningMs, long sessionId, ProbeTargets? targets = null, CancellationToken externalCt = default,
        int alertRepeatMinutes = 0, Func<DateTimeOffset, bool>? alertsSuppressed = null)
    {
        Task loop;
        lock (_sync)
        {
            if (_loop is not null && !_loop.IsCompleted)
                throw new InvalidOperationException("A monitoring loop is already running. Stop it before starting a new one.");
            _paused = false;
            _anomalyDetector?.Reset();
            _targets = ProbeTargets.Normalized(targets);
            _activeSessionId = sessionId;
            _activeGateway = gateway;
            _pendingSamples.Clear();
            _oldestPendingSample = DateTimeOffset.MinValue;
            // v2.5 audit fix: a previous loop that completed on its own
            // (StopAsync never called) left its CTS behind; dispose it
            // before replacing. The guard above proves no loop is running,
            // so nothing can still be using the old token.
            try { _cts?.Dispose(); } catch (ObjectDisposedException) { }
            _cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            loop = _loop = RunLoopAsync(gateway, Math.Clamp(intervalSeconds, 1, 3600), latencyWarningMs,
                lossWarningPercent, jitterWarningMs, sessionId, _cts.Token,
                alertRepeatMinutes is >= 1 and <= 1440 ? alertRepeatMinutes : 0, alertsSuppressed);
            _ = loop.ContinueWith(static t =>
            {
                // Observe loop faults so they never become unobserved task exceptions.
                _ = t.Exception;
            }, TaskContinuationOptions.OnlyOnFaulted);
        }
        StateChanged?.Invoke(this, MonitoringState.Running);
        return Task.CompletedTask;
    }

    public void Pause()
    {
        bool pausedNow;
        lock (_sync)
        {
            pausedNow = _loop is { IsCompleted: false } && !_paused;
            if (pausedNow) _paused = true;
        }
        if (pausedNow) StateChanged?.Invoke(this, MonitoringState.Paused);
    }

    public void Resume()
    {
        bool resumedNow;
        lock (_sync)
        {
            resumedNow = _loop is { IsCompleted: false } && _paused;
            if (resumedNow) _paused = false;
        }
        if (resumedNow) StateChanged?.Invoke(this, MonitoringState.Running);
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? loop;
        lock (_sync)
        {
            cts = _cts; loop = _loop;
            _paused = false;
        }
        var drained = loop is null || loop.IsCompleted;
        if (cts is not null)
        {
            cts.Cancel();
            if (loop is not null)
            {
                try { await loop.WaitAsync(TimeSpan.FromSeconds(10)); }
                catch (TimeoutException ex)
                {
                    // v2.3.0 (Task 3): the loop not draining within the stop
                    // budget used to vanish here; surface it like any other
                    // engine fault (both hosts record Faulted in the
                    // diagnostics log).
                    RaiseFault(ex);
                }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
                drained = loop.IsCompleted;
            }
        }
        lock (_sync)
        {
            _cts = null;
            _loop = null;
        }
        // The linked CTS is owned by this engine: dispose it once the loop has drained.
        // v2.5 audit fix: if the loop is STILL running past the budget, do not
        // dispose the CTS under it (its token is live); dispose it from the
        // loop's completion continuation instead.
        if (drained)
        {
            try { cts?.Dispose(); } catch (ObjectDisposedException) { }
        }
        else if (cts is not null && loop is not null)
        {
            _ = loop.ContinueWith(static (_, state) =>
            {
                try { ((CancellationTokenSource)state!).Dispose(); } catch (ObjectDisposedException) { }
            }, cts, TaskScheduler.Default);
        }
        StateChanged?.Invoke(this, MonitoringState.Stopped);
    }

    private async Task RunLoopAsync(string? gateway, int intervalSeconds, double latencyWarningMs,
        double lossWarningPercent, double jitterWarningMs, long sessionId, CancellationToken ct,
        int alertRepeatMinutes = 0, Func<DateTimeOffset, bool>? alertsSuppressed = null)
    {
        var previousInternetUp = true;
        var previousGatewayUp = true;
        double? previousLoss = null;
        double? previousLatency = null;
        double? previousJitter = null;
        // v1.9.0: when each still-active breach last raised an alert, for the
        // repeat reminders; and the maintenance-window suppression predicate.
        var lastAlertByBreach = new Dictionary<string, DateTimeOffset>();
        var targets = _targets;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(250, ct); } catch (OperationCanceledException) { break; }
                if (_paused) continue;
                var started = DateTimeOffset.UtcNow;
                var gatewayTask = gateway is null ? Task.FromResult<PingResult?>(null) : TryPingAsync(gateway, ct);
                var internetTask = TryPingAsync(targets.InternetHost, ct);
                var dnsTask = TryDnsAsync(targets.DnsName, ct);
                var httpTask = TryHttpAsync(targets.HttpUrl, ct);
                try { await Task.WhenAll(gatewayTask, internetTask, dnsTask, httpTask); }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    // Probe collection itself failed (e.g. a misbehaving service): report, skip, keep looping.
                    RaiseFault(ex);
                    continue;
                }
                var gatewayPing = gatewayTask.Result;
                var internetPing = internetTask.Result;
                var dnsResult = dnsTask.Result;
                var httpResult = httpTask.Result;

                var latency = internetPing?.Statistics.AverageMs;
                var jitter = latency.HasValue && previousLatency.HasValue ? Math.Abs(latency.Value - previousLatency.Value) : (double?)null;
                // The rule engine needs the PREVIOUS sample's latency/jitter to
                // detect crossings; capture them before overwriting (passing the
                // current values made threshold alerts fire only by accident).
                var rulePreviousLatency = previousLatency;
                var rulePreviousJitter = previousJitter;
                previousLatency = latency;
                previousJitter = jitter;
                var loss = internetPing?.Statistics.PacketLossPercent;
                var sample = new MonitorSampleModel(
                    started, gatewayPing?.Statistics.AverageMs, latency, loss, jitter,
                    dnsResult?.ElapsedMs, httpResult?.TotalMs,
                    gatewayPing?.Statistics.Received > 0, internetPing?.Statistics.Received > 0,
                    dnsResult?.Success == true, httpResult?.Success == true);

                var alerts = AlertRules.Evaluate(sample, latencyWarningMs, lossWarningPercent, jitterWarningMs,
                    previousInternetUp, previousGatewayUp, previousLoss, rulePreviousLatency, rulePreviousJitter);
                previousInternetUp = sample.InternetUp;
                previousGatewayUp = sample.GatewayUp;
                previousLoss = loss;
                var suppressed = alertsSuppressed is not null && alertsSuppressed(sample.Timestamp);

                try
                {
                    SampleCollected?.Invoke(this, sample);
                    _pendingSamples.Add(sample);
                    if (_oldestPendingSample == DateTimeOffset.MinValue)
                        _oldestPendingSample = sample.Timestamp;
                    if (_pendingSamples.Count >= SampleBatchSize
                        || DateTimeOffset.UtcNow - _oldestPendingSample >= SampleBatchMaxAge)
                        await FlushSamplesAsync(sessionId);
                }
                catch (Exception ex)
                {
                    // Persistence/subscriber faults must not kill the loop; surface and continue.
                    RaiseFault(ex);
                }
                if (!suppressed)
                {
                    foreach (var alert in alerts)
                    {
                        try
                        {
                            AlertRaised?.Invoke(this, alert);
                            await _events.RecordAsync(alert with { SessionId = sessionId });
                        }
                        catch (Exception ex)
                        {
                            RaiseFault(ex);
                        }
                    }
                }
                // v2.6.0 (Phase 2): smart-brain anomaly evaluation. The
                // detector always sees the sample (its persistence counters
                // need continuity), but records are only raised/recorded when
                // alerts are not suppressed — the same maintenance rule as
                // the threshold alerts above. Baselines come from the
                // "internet"/"gateway" pseudo-targets the baseline
                // repository learns from monitor_samples.
                if (_anomalyDetector is not null && _baselineProvider is not null)
                {
                    try
                    {
                        var anomalyRecords = new List<AnomalyRecord>();
                        var internetBaseline = await _baselineProvider.GetBaselineAsync("internet");
                        anomalyRecords.AddRange(_anomalyDetector.Evaluate(
                            new AnomalySample("internet", sample.Timestamp, sample.InternetMs,
                                sample.JitterMs, sample.LossPercent, sample.DnsMs), internetBaseline));
                        var gatewayBaseline = await _baselineProvider.GetBaselineAsync("gateway");
                        anomalyRecords.AddRange(_anomalyDetector.Evaluate(
                            new AnomalySample("gateway", sample.Timestamp, sample.GatewayMs), gatewayBaseline));
                        if (!suppressed)
                        {
                            foreach (var record in anomalyRecords)
                            {
                                AnomalyRaised?.Invoke(this, record);
                                await _events.RecordAsync(AnomalyEventFactory.ToNetworkEvent(record, sessionId));
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        RaiseFault(ex);
                    }
                }
                // v1.9.0 repeat reminders: track still-active breaches and
                // re-report each one every alertRepeatMinutes (0 = off).
                var breaches = AlertRules.CurrentBreaches(sample, latencyWarningMs, lossWarningPercent, jitterWarningMs);
                foreach (var alert in alerts)
                {
                    var key = alert.Category + "|" + alert.Target;
                    if (breaches.ContainsKey(key)) lastAlertByBreach[key] = sample.Timestamp;
                }
                foreach (var key in lastAlertByBreach.Keys.Where(k => !breaches.ContainsKey(k)).ToList())
                    lastAlertByBreach.Remove(key);
                if (alertRepeatMinutes > 0 && !suppressed)
                {
                    var repeatSpan = TimeSpan.FromMinutes(alertRepeatMinutes);
                    foreach (var (key, breach) in breaches)
                    {
                        if (!lastAlertByBreach.TryGetValue(key, out var lastRaised))
                        {
                            // Breach seen without a crossing alert (e.g. the
                            // monitor started mid-breach): start the clock now.
                            lastAlertByBreach[key] = sample.Timestamp;
                            continue;
                        }
                        if (sample.Timestamp - lastRaised < repeatSpan) continue;
                        lastAlertByBreach[key] = sample.Timestamp;
                        var reminder = breach with
                        {
                            Message = breach.Message + " Still ongoing.",
                            Evidence = breach.Evidence + " Still ongoing."
                        };
                        try
                        {
                            AlertRaised?.Invoke(this, reminder);
                            await _events.RecordAsync(reminder with { SessionId = sessionId });
                        }
                        catch (Exception ex)
                        {
                            RaiseFault(ex);
                        }
                    }
                }
                var elapsed = DateTimeOffset.UtcNow - started;
                var remaining = TimeSpan.FromSeconds(intervalSeconds) - elapsed;
                if (remaining > TimeSpan.Zero)
                {
                    try { await Task.Delay(remaining, ct); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }
        finally
        {
            // Flush whatever is left so stopping never loses the tail of the session.
            try { await FlushSamplesAsync(sessionId); }
            catch (Exception ex) { RaiseFault(ex); }
            // v2.3.0 (Task 2a): the loop ending — StopAsync, external cancellation,
            // any exit path — closes the session. A failure here is surfaced like
            // any other fault and leaves the session open for startup recovery
            // (ISessionStore.CloseOpenSessionsAsync) on the next launch.
            try { await CloseActiveSessionAsync(sessionId); }
            catch (Exception ex) { RaiseFault(ex); }
        }
    }

    /// <summary>
    /// v2.3.0 (Task 2a): scores the active session from its persisted detail with
    /// <see cref="QualityScorer"/> and completes it. Runs at most once per start
    /// (the active id is claimed under the lock) and never touches an
    /// already-closed session, so a caller's own CompleteSessionAsync afterwards
    /// (view model, service worker) becomes a harmless no-op in the store.
    /// The close notes record every probe target ("Gateway: …; Internet: …;
    /// DNS: …; HTTP: …") — a superset of the creation notes — so session export
    /// can attribute the per-sample measurements to their real targets.
    /// </summary>
    private async Task CloseActiveSessionAsync(long expectedSessionId)
    {
        long sessionId;
        string? gateway;
        ProbeTargets targets;
        lock (_sync)
        {
            // v2.5 audit fix: close only the session THIS loop was started
            // for. After a stop-timeout + restart, _activeSessionId belongs
            // to the new session; the old loop exiting late must not
            // complete the new session while it is still running.
            if (_activeSessionId != expectedSessionId) return;
            sessionId = _activeSessionId;
            _activeSessionId = 0;
            gateway = _activeGateway;
            targets = _targets;
        }
        if (sessionId <= 0 || _sessionStore is null) return;
        var detail = await _sessionStore.GetSessionDetailAsync(sessionId);
        if (detail is null || detail.Session.EndedAt is not null) return;
        var input = new SessionAnalysisInput(detail.PingResults, detail.DnsResults,
            detail.Traceroutes, detail.HttpResults, detail.MonitorSamples,
            detail.Bandwidth, detail.Inventory, []);
        var (score, _) = _scorer.Score(input, new ScoringWeights());
        var notes = $"Gateway: {gateway ?? "auto"}; Internet: {targets.InternetHost}; DNS: {targets.DnsName}; HTTP: {targets.HttpUrl}";
        await _sessionStore.CompleteSessionAsync(sessionId, score, notes);
    }

    /// <summary>Writes the buffered samples in one batch. The batch is moved out of the
    /// buffer before the write, so a failing flush loses only that batch (as before, a
    /// failing single write lost that sample) and never blocks later samples.</summary>
    private async Task FlushSamplesAsync(long sessionId)
    {
        if (_pendingSamples.Count == 0) return;
        var batch = _pendingSamples.ToArray();
        _pendingSamples.Clear();
        _oldestPendingSample = DateTimeOffset.MinValue;
        await _persister.SaveSamplesAsync(sessionId, batch);
    }

    private void RaiseFault(Exception ex)
    {
        try { Faulted?.Invoke(this, ex); }
        catch { /* a faulting subscriber must never kill the loop */ }
    }

    // v2.3.0 (Task 3): the probe services report ordinary failures (no reply,
    // DNS error, HTTP error) as unsuccessful RESULT objects, so an exception
    // escaping one of them is an unexpected fault, not a "target down" reading.
    // It still degrades to a null probe result (the sample marks the target
    // down, as before), but it is now surfaced through Faulted — which both
    // hosts record in the diagnostics log — instead of vanishing silently and
    // being indistinguishable from a genuine outage.
    private async Task<PingResult?> TryPingAsync(string target, CancellationToken ct)
    {
        try { return await _ping.PingOnceAsync(target, 1200, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { RaiseFault(ex); return null; }
    }

    private async Task<DnsAnswer?> TryDnsAsync(string dnsName, CancellationToken ct)
    {
        try { return await _dns.QueryAsync(dnsName, "A", null, 1800, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { RaiseFault(ex); return null; }
    }

    private async Task<HttpProbeResultModel?> TryHttpAsync(string httpUrl, CancellationToken ct)
    {
        try { return await _http.ProbeAsync(httpUrl, 2500, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { RaiseFault(ex); return null; }
    }
}
