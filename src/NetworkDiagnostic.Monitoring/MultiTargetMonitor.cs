using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Monitoring;

/// <summary>One completed probe of one target, raised per probe by
/// <see cref="MultiTargetMonitor.TargetSampleCollected"/>. Carries the raw
/// outcome plus the tracker's post-probe snapshot, so a grid UI can update a
/// row from this event alone.</summary>
public sealed record TargetSample(
    MonitorTarget Target, TargetStatusSnapshot Snapshot, TargetProbeOutcome Outcome);

/// <summary>
/// Multi-target live monitor (v2.0.0): concurrently probes every configured
/// <see cref="MonitorTarget"/> on the configured interval — Ping targets via
/// <see cref="IPingService"/>, Http targets via <see cref="IHttpProbeService"/> —
/// and maintains per-target Ok/Warning/Down state through a
/// <see cref="TargetStatusTracker"/>. Lifecycle mirrors
/// <see cref="MonitoringEngine"/>: a single active loop, pause/resume/stop,
/// state changes and faults surfaced through events, and nothing a subscriber
/// or a single target does can kill the loop — every target is probed and
/// reported in isolation, so one bad target never stops the others. Alert
/// events fire only on transitions into Down and on recovery, honouring each
/// target's <see cref="MonitorTarget.AlertsEnabled"/> switch, muted groups
/// (<see cref="AppSettings.MutedTargetGroups"/>) and maintenance windows —
/// the same suppression predicate shape the existing engine takes, built from
/// <see cref="AppSettings.MaintenanceWindows"/> when the caller does not
/// supply one (see <see cref="TargetStatusTracker.IsMaintenanceSuppressed"/>).
/// </summary>
public sealed class MultiTargetMonitor
{
    // Probe timeouts mirror MonitoringEngine's per-probe budgets.
    private const int PingTimeoutMs = 1200;
    private const int HttpTimeoutMs = 2500;
    private const int TcpTimeoutMs = 2000;

    private readonly IPingService _ping;
    private readonly IHttpProbeService _http;
    private readonly IEventRecorder? _events;
    // v2.6.0 (Phase 2): optional smart-brain anomaly detection; null (the
    // default) leaves behaviour exactly as before.
    private readonly AnomalyDetector? _anomalyDetector;
    private readonly IBaselineProvider? _baselineProvider;
    // v2.8.0 (item 6 follow-through): optional per-probe latency sample
    // persistence. Null (the default) leaves behaviour exactly as before.
    private readonly IMultiTargetSampleStore? _samples;
    private readonly object _sync = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private volatile bool _paused;

    public MultiTargetMonitor(IPingService ping, IHttpProbeService http, IEventRecorder? events = null,
        AnomalyDetector? anomalyDetector = null, IBaselineProvider? baselineProvider = null,
        IMultiTargetSampleStore? samples = null)
    {
        _ping = ping ?? throw new ArgumentNullException(nameof(ping));
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _events = events;
        _anomalyDetector = anomalyDetector;
        _baselineProvider = baselineProvider;
        _samples = samples;
    }

    /// <summary>The tracker holding live per-target/per-group state. It is
    /// reconfigured (threshold, muted groups, maintenance predicate) and seeded
    /// with the run's targets on every start; recorded state survives a restart.</summary>
    public TargetStatusTracker Tracker { get; } = new();

    /// <summary>Smart outage correlation (v2.1.0): after each probe round the
    /// snapshots are evaluated for a simultaneous mass outage; a transition
    /// raises one correlated "likely ISP/uplink" alert through the same
    /// <see cref="TargetAlertRaised"/> path as per-target alerts.</summary>
    public OutageCorrelator OutageCorrelator { get; } = new();

    public MonitoringState State { get { lock (_sync) { return _loop is null || _loop.IsCompleted ? MonitoringState.Stopped : _paused ? MonitoringState.Paused : MonitoringState.Running; } } }

    /// <summary>Raised once per completed probe (including failed probes).</summary>
    public event EventHandler<TargetSample>? TargetSampleCollected;
    /// <summary>Raised when the tracker decides a transition alerts (Down / recovery).</summary>
    public event EventHandler<NetworkEvent>? TargetAlertRaised;
    /// <summary>v2.6.0 (Phase 2): raised for every anomaly record the detector opens,
    /// escalates or closes for a Ping target; the same records are recorded as
    /// network_events via the monitor's event recorder. The GUI's anomaly seam.</summary>
    public event EventHandler<AnomalyRecord>? AnomalyRaised;
    public event EventHandler<MonitoringState>? StateChanged;
    /// <summary>Raised when a probe, the event recorder or a subscriber throws; the loop keeps running.</summary>
    public event EventHandler<Exception>? Faulted;

    /// <summary>Current snapshots for every configured/probed target — the grid's row set.</summary>
    public IReadOnlyList<TargetStatusSnapshot> Snapshots => Tracker.GetSnapshots();

    /// <summary>
    /// Starts the monitor from application settings: targets from
    /// <see cref="AppSettings.MonitorTargets"/>, interval from
    /// <see cref="AppSettings.MultiTargetIntervalSeconds"/> (clamped 1–3600),
    /// latency threshold from <see cref="AppSettings.LatencyWarningMs"/>, muted
    /// groups from <see cref="AppSettings.MutedTargetGroups"/> and maintenance
    /// suppression from <see cref="AppSettings.MaintenanceWindows"/>.
    /// <see cref="AppSettings.MultiTargetEnabled"/> is deliberately not gated
    /// on here — like the engine's other switches it is the caller's (the
    /// GUI's) decision whether to start the monitor at all.
    /// The returned task completes as soon as the loop has been started (it
    /// does NOT run for the lifetime of the monitor).
    /// </summary>
    public Task StartAsync(AppSettings settings, CancellationToken externalCt = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var windows = settings.MaintenanceWindows;
        return StartAsync(settings.MonitorTargets, settings.MultiTargetIntervalSeconds,
            settings.LatencyWarningMs, settings.MutedTargetGroups,
            alertsSuppressed: ts => TargetStatusTracker.IsMaintenanceSuppressed(ts, windows),
            externalCt);
    }

    /// <summary>
    /// Starts the monitor for an explicit target list. Targets that are null or
    /// have a blank host are skipped. Throws <see cref="InvalidOperationException"/>
    /// when a loop is already running — stop it first, as with
    /// <see cref="MonitoringEngine"/>.
    /// </summary>
    public Task StartAsync(IReadOnlyList<MonitorTarget> targets, int intervalSeconds,
        double latencyWarningMs, IReadOnlyList<string>? mutedTargetGroups = null,
        Func<DateTimeOffset, bool>? alertsSuppressed = null, CancellationToken externalCt = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var usable = targets
            .Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Host))
            .ToArray();
        Task loop;
        lock (_sync)
        {
            if (_loop is not null && !_loop.IsCompleted)
                throw new InvalidOperationException("A multi-target monitoring loop is already running. Stop it before starting a new one.");
            _paused = false;
            OutageCorrelator.Reset();
            _anomalyDetector?.Reset();
            Tracker.Configure(latencyWarningMs, mutedTargetGroups, alertsSuppressed);
            Tracker.RegisterTargets(usable);
            // v2.5 audit fix: dispose the previous loop's CTS before
            // replacing it (a self-completed loop + no StopAsync leaked it).
            try { _cts?.Dispose(); } catch (ObjectDisposedException) { }
            _cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            loop = _loop = RunLoopAsync(usable, Math.Clamp(intervalSeconds, 1, 3600), _cts.Token);
            _ = loop.ContinueWith(static t =>
            {
                // Observe loop faults so they never become unobserved task exceptions.
                _ = t.Exception;
            }, TaskContinuationOptions.OnlyOnFaulted);
        }
        StateChanged?.Invoke(this, MonitoringState.Running);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Applies new settings to a LIVE session (v2.6.0, Phase 0 item 6 — the
    /// owner-reported "multi-target settings cannot be applied" bug). Before
    /// this method existed there was NO way to make a running session pick up
    /// saved settings: the loop captures its target list and interval at
    /// <see cref="StartAsync(AppSettings, CancellationToken)"/> time, a second
    /// StartAsync throws while a loop is running, and the GUI's
    /// SettingsChanged handler left a running monitor untouched — so edits
    /// saved in Settings changed the file but the session probed the old
    /// targets at the old interval forever.
    /// Semantics: a stopped monitor is left alone (returns false — the next
    /// manual start reads the settings itself). A running or paused monitor
    /// is stopped and, when the new settings still enable multi-target
    /// monitoring with at least one usable target, restarted from
    /// <paramref name="settings"/> (new targets, interval, thresholds, muted
    /// groups and maintenance windows); a paused session is paused again
    /// after the restart. When the new settings disable the feature or leave
    /// no usable target, the monitor simply stays stopped. Tracker snapshots
    /// for targets that no longer exist are pruned; surviving targets keep
    /// their recorded state. Returns true when a live session was applied to.
    /// </summary>
    public async Task<bool> ApplySettingsAsync(AppSettings settings, CancellationToken externalCt = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var state = State;
        if (state == MonitoringState.Stopped) return false;
        var wasPaused = state == MonitoringState.Paused;
        await StopAsync();
        var usable = (settings.MonitorTargets ?? [])
            .Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Host))
            .ToArray();
        Tracker.RetainTargets(usable);
        if (!settings.MultiTargetEnabled || usable.Length == 0) return true;
        await StartAsync(settings, externalCt);
        if (wasPaused) Pause();
        return true;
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
                    // v2.4.0 (Phase 0): parity with MonitoringEngine.StopAsync
                    // (v2.3.0) — a loop that does not drain within the stop
                    // budget is surfaced through Faulted, not swallowed.
                    RaiseFault(ex);
                }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
                drained = loop.IsCompleted;
            }
        }
        lock (_sync)
        {
            // v2.9.0 (Part C, finding 4): only clear the fields when they
            // still belong to THIS loop — a watchdog/apply restart may
            // already have installed a new loop, and clearing its fields
            // here would orphan it (the old code cleared unconditionally).
            if (ReferenceEquals(_cts, cts)) _cts = null;
            if (ReferenceEquals(_loop, loop)) _loop = null;
        }
        // The linked CTS is owned by this monitor: dispose it once the loop has drained.
        // v2.9.0 (finding 4): the pre-fix code disposed the CTS even when
        // the loop had NOT drained — the exact bug MonitoringEngine was
        // fixed for in v2.5 — leaving a zombie loop probing on a disposed
        // token while a fresh loop started beside it. Mirror the engine:
        // dispose on drain, otherwise from the completion continuation.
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

    private async Task RunLoopAsync(IReadOnlyList<MonitorTarget> targets, int intervalSeconds, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(250, ct); } catch (OperationCanceledException) { break; }
            if (_paused) continue;
            var started = DateTimeOffset.UtcNow;

            // Probe every target concurrently; each probe is fault-isolated, so
            // WhenAll itself can only fault on cancellation.
            var probes = targets.Select(t => ProbeAndReportAsync(t, ct)).ToArray();
            try { await Task.WhenAll(probes); }
            catch (OperationCanceledException) { break; }

            // Smart outage correlation (v2.1.0): one explanatory alert when a
            // round leaves most targets down at once, and one on recovery.
            try
            {
                if (OutageCorrelator.Evaluate(Tracker.GetSnapshots(), DateTimeOffset.UtcNow) is { } outageEvent)
                {
                    TargetAlertRaised?.Invoke(this, outageEvent);
                    if (_events is not null) await _events.RecordAsync(outageEvent);
                }
            }
            catch (Exception ex)
            {
                RaiseFault(ex);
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

    /// <summary>Probes one target, feeds the outcome to the tracker and raises
    /// the sample/alert events. Never throws (except on cancellation, which the
    /// caller handles): a failing probe becomes a Down outcome, and failing
    /// subscribers/recorders are surfaced through <see cref="Faulted"/>.</summary>
    private async Task ProbeAndReportAsync(MonitorTarget target, CancellationToken ct)
    {
        var outcome = await ProbeAsync(target, ct);
        if (ct.IsCancellationRequested) return;

        var transition = Tracker.Apply(target, outcome);
        // v2.8.0 (item 6 follow-through): persist EVERY probe's latency
        // sample (not just alert transitions), so the desktop overlay
        // chart, the grid sparklines and the web multi-target section can
        // plot persisted per-target latency history. Fault-isolated like
        // everything else in this method: a failing store surfaces through
        // Faulted and never stops the loop or the other targets.
        if (_samples is not null)
        {
            try
            {
                await _samples.RecordAsync(transition.Current.Name, transition.Current.Host,
                    outcome.Timestamp, outcome.LatencyMs, outcome.Reachable);
            }
            catch (Exception ex)
            {
                RaiseFault(ex);
            }
        }
        try
        {
            TargetSampleCollected?.Invoke(this, new TargetSample(target, transition.Current, outcome));
        }
        catch (Exception ex)
        {
            RaiseFault(ex);
        }
        if (transition.Alert is { } alert)
        {
            try
            {
                TargetAlertRaised?.Invoke(this, alert);
                if (_events is not null) await _events.RecordAsync(alert);
            }
            catch (Exception ex)
            {
                RaiseFault(ex);
            }
        }
        // v2.6.0 (Phase 2): anomaly evaluation for Ping targets only — their
        // latency is comparable to the ping_results baselines learned per
        // host. HTTP total time and TCP connect time measure different
        // quantities and are deliberately not fed against ping baselines.
        // The baseline is looked up by host (the ping_results target key),
        // falling back to the display name.
        if (_anomalyDetector is not null && _baselineProvider is not null
            && target.Kind == MonitorTargetKind.Ping)
        {
            try
            {
                var baseline = await _baselineProvider.GetBaselineAsync(target.Host.Trim(), ct);
                var name = TargetStatusTracker.DisplayName(target);
                var sample = new AnomalySample(name, outcome.Timestamp, outcome.LatencyMs,
                    LossPercent: outcome.Reachable ? 0 : 100);
                foreach (var record in _anomalyDetector.Evaluate(sample, baseline))
                {
                    AnomalyRaised?.Invoke(this, record);
                    if (_events is not null)
                        await _events.RecordAsync(AnomalyEventFactory.ToNetworkEvent(record));
                }
            }
            catch (Exception ex)
            {
                RaiseFault(ex);
            }
        }
    }

    private async Task<TargetProbeOutcome> ProbeAsync(MonitorTarget target, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        try
        {
            if (target.Kind == MonitorTargetKind.Http)
            {
                var url = !string.IsNullOrWhiteSpace(target.HttpUrl) ? target.HttpUrl.Trim()
                    : "https://" + target.Host.Trim();
                var result = await _http.ProbeAsync(url, HttpTimeoutMs, ct);
                return result is null
                    ? new TargetProbeOutcome(false, null, started, "HTTP probe returned no result.")
                    : new TargetProbeOutcome(result.Success, result.TotalMs, started, result.Error);
            }
            if (target.Kind == MonitorTargetKind.TcpPort)
            {
                // TCP connect check (v2.1.0): reachable = the connect completes
                // within the budget; latency = connect time. A refused connect
                // still proves the host is up at IP level, but the monitored
                // service is down, which is what this target kind watches.
                if (target.Port is < 1 or > 65535)
                    return new TargetProbeOutcome(false, null, started,
                        $"TCP target has no valid port configured (port {target.Port}).");
                return await TcpPortProbe.ProbeAsync(target.Host.Trim(), target.Port, TcpTimeoutMs, started, ct);
            }
            var ping = await _ping.PingOnceAsync(target.Host.Trim(), PingTimeoutMs, ct);
            return ping is null
                ? new TargetProbeOutcome(false, null, started, "Ping returned no result.")
                : new TargetProbeOutcome(ping.Statistics.Received > 0, ping.Statistics.AverageMs, started);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // Fault isolation: a throwing probe marks only its own target down.
            return new TargetProbeOutcome(false, null, started, ex.Message);
        }
    }

    private void RaiseFault(Exception ex)
    {
        try { Faulted?.Invoke(this, ex); }
        catch { /* a faulting subscriber must never kill the loop */ }
    }
}
