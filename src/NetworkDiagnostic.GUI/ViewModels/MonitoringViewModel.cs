using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.Core.Time;
using NetworkDiagnostic.Core.Validation;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Monitoring;
using NetworkDiagnostic.Visualization.Controls;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class MonitoringViewModel : ObservableObject
{
    private static readonly System.Text.Json.JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };
    private readonly MonitoringEngine _engine;
    private readonly MultiTargetMonitor _multiTarget;
    private readonly ISessionStore _sessions;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;
    private readonly AppDiagnosticsLog? _diagnostics;
    private readonly IBaselineProvider? _baselineProvider;
    // v2.8.0 (item 6 follow-through + item 17): the persisted multi-target
    // sample store the charts read back through, plus the live per-target
    // point queues behind the overlay chart and the grid sparklines.
    private readonly IMultiTargetSampleStore? _multiTargetSamples;
    private readonly Dictionary<string, List<TimePoint>> _targetHistory =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Queue<double>> _targetSparkData =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ChartEventMarker> _targetDisconnects = [];
    private long _sessionId;
    /// <summary>Latest engine sample, kept for root-cause signal building
    /// (v2.6.0, Phase 2). Written on the UI thread in OnSample.</summary>
    private MonitorSampleModel? _lastSample;

    // ── v2.9.0 (Part 0, items 1+2): pipeline watchdogs + view gating ──
    // Both engines are watched by Core PipelineWatchdog state machines,
    // evaluated on a 1 s dispatcher timer against PRODUCTION counters
    // incremented on the producing thread (before any UI marshaling), so
    // a loop that silently stops producing is restarted and logged
    // instead of the section sitting empty until the app restarts. The
    // effective stall window is floored at twice the probe interval plus
    // the probe budget — a slow-but-healthy cadence never trips it.
    private readonly PipelineWatchdog _engineWatchdog = new("Live Monitoring", TimeSpan.FromSeconds(3));
    private readonly PipelineWatchdog _multiTargetWatchdog = new("Multi-target monitoring", TimeSpan.FromSeconds(3));
    private readonly DispatcherTimer _watchdogTimer;
    private long _engineSamplesProduced;
    private long _multiTargetSamplesProduced;
    private bool _watchdogRestartInFlight;
    private EngineStartArgs? _lastEngineStart;

    private sealed record EngineStartArgs(string? Gateway, int IntervalSeconds,
        double LatencyWarningMs, double LossWarningPercent, double JitterWarningMs,
        ProbeTargets Targets, int AlertRepeatMinutes, Func<DateTimeOffset, bool>? AlertsSuppressed);

    /// <summary>v2.9.0 (Part 0, item 2): false while the Monitoring page
    /// is not the visible section. Samples are still recorded (on the
    /// engine thread, without dispatcher marshaling) but the derived UI
    /// updates are skipped; the page re-renders current state on return.</summary>
    public bool IsViewActive { get; set; } = true;

    private readonly SectionHealthRegistry? _health;

    public MonitoringViewModel(MonitoringEngine engine, ISessionStore sessions, ISettingsService settings, IUiNotifier notifier,
        MultiTargetMonitor multiTarget, AppDiagnosticsLog? diagnostics = null, IBaselineProvider? baselineProvider = null,
        IMultiTargetSampleStore? multiTargetSamples = null, SectionHealthRegistry? health = null)
    {
        _engine = engine; _sessions = sessions; _settings = settings; _notifier = notifier;
        _multiTarget = multiTarget;
        _diagnostics = diagnostics;
        _baselineProvider = baselineProvider;
        _multiTargetSamples = multiTargetSamples;
        _health = health;
        // v2.9.0 (Part 0, item 1): watchdog stall events go to the
        // Diagnostics Log and the System Status health indicators.
        _engineWatchdog.StallDetected += (_, info) => RecordWatchdogStall(info);
        _multiTargetWatchdog.StallDetected += (_, info) => RecordWatchdogStall(info);
        _watchdogTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _watchdogTimer.Tick += OnWatchdogTick;
        _watchdogTimer.Start();
        // v2.6.0 (Phase 2): anomaly display subscription. Both engines and
        // this view model are app-lifetime singletons (the same lifetime as
        // the existing SampleCollected/AlertRaised subscriptions above), so
        // constructor subscription matches the established pattern and
        // cannot leak a page: pages never subscribe to the engines or to
        // this view model for anomalies — the page only binds collections.
        _engine.AnomalyRaised += OnAnomaly;
        _multiTarget.AnomalyRaised += OnAnomaly;
        _multiTargetEnabled = settings.Current.MultiTargetEnabled;
        _multiTarget.TargetSampleCollected += OnTargetSample;
        _multiTarget.TargetAlertRaised += OnAlert;
        // v2.2.0: multi-target faults and state changes are surfaced in the page
        // (previously Faulted was never subscribed and loop faults were invisible).
        _multiTarget.Faulted += OnMultiTargetFaulted;
        _multiTarget.StateChanged += OnMultiTargetStateChanged;
        SeedMultiTargetRows();
        RefreshMultiTargetStatusMessage();
        // v2.8.0: seed the multi-target charts from persisted history.
        _ = SeedMultiTargetHistoryAsync();
        // v2.2.0: a Settings save is reflected immediately — re-seed the grid and
        // re-evaluate the start gate instead of waiting for the next engine Start.
        // v2.6.0 (Phase 0, item 6): a save while a multi-target session is
        // RUNNING used to do nothing at all to that session (reseed was
        // stopped-only and the start path early-returns while running, while
        // the monitor itself had no reconfigure API) — the owner reported
        // this as "multi-target settings cannot be applied". A running/paused
        // session now actually applies the saved settings via
        // ApplyMultiTargetSettingsAsync.
        _settings.SettingsChanged += (_, _) => _ = App.Current.Dispatcher.InvokeAsync(async () =>
        {
            MultiTargetEnabled = _settings.Current.MultiTargetEnabled;
            if (_multiTarget.State == MonitoringState.Stopped)
            {
                SeedMultiTargetRows();
                RefreshMultiTargetStatusMessage();
            }
            else
            {
                await ApplyMultiTargetSettingsAsync();
            }
        });
        _engine.SampleCollected += OnSample;
        _engine.AlertRaised += OnAlert;
        // Engine faults (persistence/subscriber failures) never kill the loop; surface them.
        // v2.3.0 (Task 3): they also land in the Diagnostics Log — previously
        // the GUI host only flashed a transient status line (the Service host
        // already recorded engine Faulted), so a failing session store was
        // invisible once the status text scrolled away.
        // Async marshaling: the engine loop never blocks waiting on the UI queue.
        _engine.Faulted += (_, ex) =>
        {
            _diagnostics?.Add("Monitoring", $"Monitoring engine fault: {ex.GetType().Name}: {ex.Message}");
            _ = App.Current.Dispatcher.InvokeAsync(() =>
                _notifier.SetStatus(string.Format(CultureInfo.CurrentCulture, 
                    LocalizationService.Get("Str.Vm.Monitoring.Warning", "Monitoring warning: {0} — the loop continues."),
                    ex.GetType().Name)));
        };
        _engine.StateChanged += (_, state) => _ = App.Current.Dispatcher.InvokeAsync(() =>
        {
            // v2.9.0: the engine watchdog arms only while the loop is
            // actually running (a paused loop produces nothing by design).
            _engineWatchdog.SetRunning(state == MonitoringState.Running);
            State = state.ToString();
            IsRunning = state != MonitoringState.Stopped;
            StartEnabled = state == MonitoringState.Stopped;
            PauseEnabled = state == MonitoringState.Running;
            ResumeEnabled = state == MonitoringState.Paused;
            StopEnabled = state != MonitoringState.Stopped;
            _notifier.SetStatus(string.Format(CultureInfo.CurrentCulture, 
                LocalizationService.Get("Str.Vm.Monitoring.State", "Monitoring {0}."),
                state.ToString().ToLowerInvariant()));
        });
        _intervalText = _settings.Current.MonitorIntervalSeconds.ToString(CultureInfo.CurrentCulture);
    }

    [ObservableProperty] private string _gatewayTarget = "";

    /// <summary>Gateway-target warning (v2.3.0): set when the configured
    /// gateway target is classified as problematic by
    /// <see cref="GatewayTargetClassifier"/> (same as the Internet target, a
    /// public host name/IP) or when live samples make the gateway look like
    /// an Internet path. Empty = no warning. The Monitoring page can bind
    /// this next to the gateway field; the same text is also toasted and
    /// recorded in the diagnostics log when monitoring starts.</summary>
    [ObservableProperty] private string _gatewayWarning = "";

    /// <summary>Honest label for the HTTP chart series (v2.3.0): the probe is
    /// a HEAD request (ranged-GET fallback) measuring response time only —
    /// it no longer downloads the page body. MonitoringPage.xaml.cs still
    /// hard-codes its own chart title; this is the canonical text for it.
    /// Localized since v2.3.0 round 3 (was a const; now resolved through the
    /// string dictionaries on every access, English fallback as before).</summary>
    public static string HttpSeriesLabel => LocalizationService.Get("Str.Vm.Monitoring.HttpSeriesLabel", "HTTP response (HEAD) (ms)");

    private bool _gatewayPlausibilityWarned;
    private readonly List<double?> _recentGatewayMs = [];
    private readonly List<double?> _recentInternetMs = [];

    /// <summary>Live gateway check on every edit of the gateway field:
    /// classification is pure (no DNS), so it is safe on the UI thread.</summary>
    partial void OnGatewayTargetChanged(string value)
    {
        var config = MonitoringProfiles.Resolve(_settings.Current);
        var effective = config.GatewayTarget ?? (string.IsNullOrWhiteSpace(value) ? null : value.Trim());
        GatewayWarning = LocalizedGatewayWarning(
            GatewayTargetClassifier.Classify(effective, config.InternetHost)) ?? "";
    }

    /// <summary>Localized form of the gateway-target warning (v2.3.0 round 3):
    /// composed from dictionary templates keyed by the classifier's issue
    /// flags, so Persian mode shows a Persian warning. Falls back to the Core
    /// English text (<see cref="GatewayTargetClassifier.BuildWarning"/>) when
    /// a classification carries an issue with no localized reason template or
    /// a template fails to format.</summary>
    private static string? LocalizedGatewayWarning(GatewayTargetClassification classification)
    {
        if (!classification.HasIssue || classification.Gateway is null) return null;
        var reasons = new List<string>();
        if (classification.IsSameAsInternet)
            reasons.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Monitoring.GatewayReasonSameAsInternet",
                "it is the same target as the Internet probe ('{0}')"), classification.Internet));
        if (classification.Issues.HasFlag(GatewayTargetIssues.PublicHostname))
            reasons.Add(LocalizationService.Get("Str.Vm.Monitoring.GatewayReasonPublicHostname",
                "it is a public host name, not a private LAN address"));
        if (classification.Issues.HasFlag(GatewayTargetIssues.PublicAddress))
            reasons.Add(LocalizationService.Get("Str.Vm.Monitoring.GatewayReasonPublicAddress",
                "it is a public IP address, not a private LAN address"));
        if (reasons.Count == 0) return GatewayTargetClassifier.BuildWarning(classification);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Monitoring.GatewayWarningTemplate",
                "Gateway target '{0}' looks wrong: {1}. Gateway and Internet will measure nearly the same path, so LAN latency/jitter warnings may mislead. Use your router's private IP (for example 192.168.1.1) as the gateway target, or leave it empty for auto-detection."),
                classification.Gateway, string.Join("; ", reasons));
        }
        catch (FormatException)
        {
            return GatewayTargetClassifier.BuildWarning(classification);
        }
    }

    /// <summary>Localized form of the runtime same-path plausibility warning
    /// (v2.3.0 round 3); falls back to the Core English text on any
    /// formatting failure.</summary>
    private static string LocalizedPlausibilityWarning(double gatewayMedianMs)
    {
        try
        {
            return string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Monitoring.GatewayPlausibilityWarning",
                "Gateway latency is implausibly high for a LAN hop (median {0:F0} ms over the recent samples, LAN threshold {1:F0} ms) and tracks the Internet latency closely — the gateway target is probably a public host, so Gateway and Internet are measuring nearly the same path and LAN latency/jitter warnings may mislead."),
                gatewayMedianMs, GatewayTargetClassifier.LanPlausibilityThresholdMs);
        }
        catch (FormatException)
        {
            return GatewayTargetClassifier.BuildPlausibilityWarning(gatewayMedianMs);
        }
    }

    /// <summary>Start-time gateway warning (v2.3.0): surfaces the classifier
    /// verdict as a toast + status + diagnostics-log entry. Warning only —
    /// monitoring still starts; the engine's alert logic is unchanged.</summary>
    private void WarnIfGatewayTargetProblematic(string? gateway, string internetHost)
    {
        var warning = LocalizedGatewayWarning(
            GatewayTargetClassifier.Classify(gateway, internetHost));
        GatewayWarning = warning ?? "";
        if (warning is null) return;
        _diagnostics?.Add("Monitoring", "Gateway target warning: " + warning);
        _notifier.ShowToast(warning, "Warning");
        _notifier.SetStatus(warning);
    }

    // The interval is kept as text so every keystroke stays visible (UpdateSourceTrigger=PropertyChanged),
    // then parsed and validated when the monitoring starts. Invalid input disables Start with a hint.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IntervalHint))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private string _intervalText;

    public string IntervalHint
    {
        get
        {
            if (string.IsNullOrWhiteSpace(IntervalText)) return LocalizationService.Get("Str.Vm.Monitoring.IntervalHintRange", "Interval in seconds (1–3600).");
            if (!int.TryParse(IntervalText, out var value)) return LocalizationService.Get("Str.Vm.Monitoring.IntervalHintNumbersOnly", "Numbers only.");
            if (value < 1 || value > 3600) return LocalizationService.Get("Str.Vm.Monitoring.IntervalHintRangeValue", "Value must be between 1 and 3600.");
            return "";
        }
    }

    private bool TryGetIntervalSeconds(out int seconds)
    {
        if (int.TryParse(IntervalText, out var value) && value is >= 1 and <= 3600) { seconds = value; return true; }
        seconds = 0;
        return false;
    }

    public bool IntervalValid => TryGetIntervalSeconds(out _);

    [ObservableProperty] private string _state = "Stopped";
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _startEnabled = true;
    [ObservableProperty] private bool _pauseEnabled;
    [ObservableProperty] private bool _resumeEnabled;
    [ObservableProperty] private bool _stopEnabled;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvailabilityText))]
    [NotifyPropertyChangedFor(nameof(AvgLatencyText))]
    [NotifyPropertyChangedFor(nameof(StabilityText))]
    private int _sampleCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvailabilityText))]
    private double _availabilityPercent = 100;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvgLatencyText))]
    private double _avgLatency;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StabilityText))]
    private double _stabilityScore;

    // v2.9.2 (Bug 5): with zero samples the header showed "Availability
    // 100.0%" and "Stability 0/100" — a perfect score and a zero score
    // for data that does not exist. The display texts show "—" until
    // the first sample; the raw values keep their engine semantics
    // (session completion and the dashboard snapshot already guard the
    // zero-sample case separately).
    /// <summary>Availability for display: "—" until the first sample exists.</summary>
    public string AvailabilityText => SampleCount == 0
        ? "—"
        : string.Format(CultureInfo.CurrentCulture, "{0:F1}%", AvailabilityPercent);

    /// <summary>Average latency for display: "—" until the first sample exists.</summary>
    public string AvgLatencyText => SampleCount == 0
        ? "—"
        : string.Format(CultureInfo.CurrentCulture, "{0:F1} ms", AvgLatency);

    /// <summary>Stability for display: "—" until the first sample exists.</summary>
    public string StabilityText => SampleCount == 0
        ? "—"
        : string.Format(CultureInfo.CurrentCulture, "{0:F0}/100", StabilityScore);

    public TimeSeriesBuffer LatencySeries { get; } = new(6000);
    public TimeSeriesBuffer LossSeries { get; } = new(6000);
    public TimeSeriesBuffer JitterSeries { get; } = new(6000);
    public TimeSeriesBuffer DnsSeries { get; } = new(6000);
    public TimeSeriesBuffer HttpSeries { get; } = new(6000);
    public TimeSeriesBuffer QualitySeries { get; } = new(6000);

    /// <summary>Multi-target grid rows (v2.0.0), one per configured target, grouped by Group in the page.</summary>
    public ObservableCollection<TargetGridRow> MultiTargets { get; } = [];

    [ObservableProperty] private bool _multiTargetEnabled;
    [ObservableProperty] private string _multiTargetState = "Stopped";

    // v2.9.2 (Bug 5): the multi-target Start/Stop buttons were always
    // enabled (like the engine buttons, whose Enabled flags existed but
    // were never bound). These track the actual multi-target state.
    [ObservableProperty] private bool _multiTargetStartEnabled = true;
    [ObservableProperty] private bool _multiTargetStopEnabled;

    partial void OnMultiTargetStateChanged(string value)
    {
        MultiTargetStartEnabled = value is "Stopped" or "Disabled" or "Error";
        MultiTargetStopEnabled = value is "Running" or "Paused";
    }

    /// <summary>Why the multi-target monitor can or cannot run (v2.2.0): the
    /// <see cref="MultiTargetGate"/> verdict, kept current on construction, on
    /// settings changes and on every monitor state change, so a Disabled/Error
    /// state in the page always carries its reason next to it.</summary>
    [ObservableProperty] private string _multiTargetStatusMessage = "";

    private void SeedMultiTargetRows()
    {
        MultiTargets.Clear();
        foreach (var target in _settings.Current.MonitorTargets ?? [])
        {
            if (target is null || string.IsNullOrWhiteSpace(target.Host)) continue;
            MultiTargets.Add(new TargetGridRow
            {
                Name = string.IsNullOrWhiteSpace(target.Name) ? target.Host.Trim() : target.Name.Trim(),
                Host = target.Host.Trim(),
                Group = (target.Group ?? "").Trim()
            });
        }
    }

    private void OnTargetSample(object? sender, TargetSample sample)
    {
        // v2.9.0: production counted on the producing thread (watchdog).
        System.Threading.Interlocked.Increment(ref _multiTargetSamplesProduced);
        _ = App.Current.Dispatcher.InvokeAsync(() =>
        {
          try
          {
            var snapshot = sample.Snapshot;
            // Row identity is the Name+Host composite (both trimmed): name-only
            // matching collapsed two targets that share a name onto one row and
            // left whitespace-differing names as permanent zombie rows (v2.2.0).
            var row = MultiTargets.FirstOrDefault(r =>
                string.Equals(r.Name.Trim(), snapshot.Name.Trim(), StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.Host.Trim(), snapshot.Host.Trim(), StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                row = new TargetGridRow { Name = snapshot.Name.Trim(), Host = snapshot.Host.Trim(), Group = snapshot.Group };
                MultiTargets.Add(row);
            }
            row.Host = snapshot.Host;
            row.Group = snapshot.Group;
            row.Status = snapshot.Status.ToString();
            row.LastLatencyMs = snapshot.LastLatencyMs;
            row.Error = sample.Outcome.Error ?? "";
            row.LatencyText = snapshot.LastLatencyMs is { } ms ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Monitoring.LatencyMs", "{0:F1} ms"), ms) : "—";
            row.LastChecked = snapshot.LastCheckedUtc?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture) ?? "—";
            TrackTargetPoint(row, sample);
          }
          catch (Exception ex)
          {
              _diagnostics?.Add(DiagnosticsCategories.MultiTarget,
                  $"Target sample display update faulted: {ex.GetType().Name}: {ex.Message}");
          }
        });
    }

    private static string TargetKey(string name, string host) => $"{name.Trim()}|{host.Trim()}";

    /// <summary>v2.8.0 (items 6/17): feeds the overlay chart history, the
    /// row sparkline and the disconnect markers from one live sample. The
    /// same points are persisted by the monitor into the sample store;
    /// this in-memory copy is what the page renders between store seeds.</summary>
    private void TrackTargetPoint(TargetGridRow row, TargetSample sample)
    {
        var key = TargetKey(row.Name, row.Host);
        if (sample.Outcome.LatencyMs is { } latency)
        {
            if (!_targetHistory.TryGetValue(key, out var history))
            {
                history = [];
                _targetHistory[key] = history;
            }
            history.Add(new TimePoint(sample.Outcome.Timestamp, latency));
            while (history.Count > 600) history.RemoveAt(0);
            if (!_targetSparkData.TryGetValue(key, out var spark))
            {
                spark = new Queue<double>();
                _targetSparkData[key] = spark;
            }
            spark.Enqueue(latency);
            while (spark.Count > 40) spark.Dequeue();
            row.SparklinePoints = new PointCollection(
                ChartSeriesMath.Sparkline([.. spark], width: 64, height: 18)
                    .Select(p => new System.Windows.Point(p.X, p.Y)));
        }
        else if (!sample.Outcome.Reachable)
        {
            _targetDisconnects.Add(new ChartEventMarker(sample.Outcome.Timestamp, row.Name));
            while (_targetDisconnects.Count > 50) _targetDisconnects.RemoveAt(0);
        }
    }

    /// <summary>v2.9.0 (Part A): overlay series order chosen on the
    /// Monitoring page ("Name" / "Latency" / "Status"), persisted in
    /// settings by the page.</summary>
    public string OverlaySortMode { get; set; } = "Name";

    /// <summary>The combined multi-target overlay series (item 17): one
    /// series per target, seeded from the persisted sample store and then
    /// extended live by <see cref="OnTargetSample"/>, ordered per
    /// <see cref="OverlaySortMode"/> (v2.9.0 Part A).</summary>
    public IReadOnlyList<TimeSeries> MultiTargetHistory
    {
        get
        {
            var series = _targetHistory
                .Where(kv => kv.Value.Count > 0)
                .Select(kv => new TimeSeries(kv.Key.Split('|')[0], [.. kv.Value]))
                .ToList();
            switch (OverlaySortMode)
            {
                case "Latency":
                    series.Sort((a, b) =>
                    {
                        var byValue = LastValue(b).CompareTo(LastValue(a));
                        return byValue != 0 ? byValue : string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
                    });
                    break;
                case "Status":
                    series.Sort((a, b) =>
                    {
                        var byRank = StatusRank(a.Label).CompareTo(StatusRank(b.Label));
                        return byRank != 0 ? byRank : string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
                    });
                    break;
                default:
                    series.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));
                    break;
            }
            return series;

            static double LastValue(TimeSeries s) =>
                s.Points.Count > 0 ? s.Points[^1].Value : double.NegativeInfinity;
        }
    }

    private int StatusRank(string targetName)
    {
        var row = MultiTargets.FirstOrDefault(r =>
            string.Equals(r.Name, targetName, StringComparison.OrdinalIgnoreCase));
        return row?.Status switch
        {
            "Down" => 0,
            "Warning" => 1,
            "Ok" => 2,
            _ => 3
        };
    }

    /// <summary>Disconnect markers for the overlay chart (item 14).</summary>
    public IReadOnlyList<ChartEventMarker> MultiTargetDisconnectMarkers => _targetDisconnects;

    /// <summary>
    /// Seeds the overlay history + sparklines from the PERSISTED sample
    /// store (v2.8.0 item 6 acceptance: the charts plot persisted history,
    /// not only the live session) — the exact
    /// <see cref="IMultiTargetSampleStore.QueryAsync"/> the web dashboard
    /// uses. Fire-and-forget from the constructor and from multi-target
    /// start; failures land in the Diagnostics Log, never in the UI path.
    /// </summary>
    // v2.9.0 (Part C, finding 27): seed single-flight state. Overlapping
    // seeds (constructor + start + settings-apply) used to race: a slow
    // seed landing after live samples arrived replaced the history
    // wholesale, discarding live points, and the merged list bypassed
    // the 600-point cap. A seed requested while one runs is remembered
    // and runs once more after it.
    private int _seedInFlight;
    private int _seedAgain;

    public async Task SeedMultiTargetHistoryAsync()
    {
        if (_multiTargetSamples is null) return;
        if (System.Threading.Interlocked.Exchange(ref _seedInFlight, 1) == 1)
        {
            System.Threading.Interlocked.Exchange(ref _seedAgain, 1);
            return;
        }
        try
        {
            do
            {
                System.Threading.Interlocked.Exchange(ref _seedAgain, 0);
                await SeedMultiTargetHistoryOnceAsync();
            }
            while (System.Threading.Volatile.Read(ref _seedAgain) == 1);
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref _seedInFlight, 0);
        }
    }

    private async Task SeedMultiTargetHistoryOnceAsync()
    {
        try
        {
            var series = await _multiTargetSamples!.QueryAsync(DateTimeOffset.UtcNow.AddHours(-24), 600);
            await App.Current.Dispatcher.InvokeAsync(() =>
            {
                foreach (var s in series)
                {
                    var key = TargetKey(s.Name, s.Host);
                    var points = s.Points
                        .Where(p => p.LatencyMs.HasValue)
                        .Select(p => new TimePoint(p.Timestamp, p.LatencyMs!.Value))
                        .ToList();
                    if (points.Count == 0) continue;
                    // Finding 27: merge persisted + live BY TIMESTAMP
                    // (never a wholesale replace): live points that
                    // arrived while the query ran survive wherever they
                    // belong, duplicates collapse, and the same 600-point
                    // cap TrackTargetPoint enforces is applied.
                    if (_targetHistory.TryGetValue(key, out var live) && live.Count > 0)
                    {
                        points.AddRange(live);
                        points.Sort((a, b) => a.Time.CompareTo(b.Time));
                        var deduped = new List<TimePoint>(points.Count);
                        foreach (var p in points)
                            if (deduped.Count == 0 || deduped[^1].Time != p.Time)
                                deduped.Add(p);
                        points = deduped;
                    }
                    if (points.Count > 600) points.RemoveRange(0, points.Count - 600);
                    _targetHistory[key] = points;
                    var row = MultiTargets.FirstOrDefault(r =>
                        string.Equals(TargetKey(r.Name, r.Host), key, StringComparison.OrdinalIgnoreCase));
                    if (row is not null)
                    {
                        var tail = points.TakeLast(40).Select(p => p.Value).ToList();
                        row.SparklinePoints = new PointCollection(
                            ChartSeriesMath.Sparkline(tail, width: 64, height: 18)
                                .Select(p => new System.Windows.Point(p.X, p.Y)));
                    }
                }
            });
        }
        catch (Exception ex)
        {
            _diagnostics?.Add(DiagnosticsCategories.MultiTarget,
                $"Multi-target history seed failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Re-evaluates the multi-target start gate and stores its verdict
    /// in <see cref="MultiTargetStatusMessage"/> (v2.2.0).</summary>
    private void RefreshMultiTargetStatusMessage()
    {
        var gate = MultiTargetGate.Evaluate(_settings.Current);
        if (!string.IsNullOrWhiteSpace(gate.Reason))
            MultiTargetStatusMessage = gate.Reason;
    }

    private void OnMultiTargetStateChanged(object? sender, MonitoringState state)
    {
        // v2.9.0: the multi-target watchdog arms only while running.
        _multiTargetWatchdog.SetRunning(state == MonitoringState.Running);
        _ = App.Current.Dispatcher.InvokeAsync(() =>
        {
            MultiTargetState = state.ToString();
            RefreshMultiTargetStatusMessage();
        });
    }

    private void OnMultiTargetFaulted(object? sender, Exception ex)
    {
        _diagnostics?.Add(DiagnosticsCategories.MultiTarget, $"Multi-target monitor fault: {ex.GetType().Name}: {ex.Message}");
        _ = App.Current.Dispatcher.InvokeAsync(() =>
        {
            MultiTargetStatusMessage = string.Format(CultureInfo.CurrentCulture, 
                LocalizationService.Get("Str.Vm.Monitoring.MultiTargetFault", "Multi-target monitor fault: {0}"), ex.Message);
            _notifier.SetStatus(MultiTargetStatusMessage);
        });
    }

    /// <summary>Starts the multi-target monitor alongside the engine when enabled in settings.</summary>
    private async Task StartMultiTargetAsync() => await StartMultiTargetCoreAsync();

    /// <summary>Shared multi-target start (v2.2.0): gate first (Disabled always
    /// carries the gate's reason), never double-starts — the monitor throws when
    /// a loop is already running, so a running/paused monitor is left alone.</summary>
    private async Task StartMultiTargetCoreAsync()
    {
        MultiTargetEnabled = _settings.Current.MultiTargetEnabled;
        if (_multiTarget.State != MonitoringState.Stopped)
        {
            MultiTargetState = _multiTarget.State.ToString();
            RefreshMultiTargetStatusMessage();
            return;
        }
        SeedMultiTargetRows();
        var gate = MultiTargetGate.Evaluate(_settings.Current);
        if (!gate.CanStart)
        {
            MultiTargetState = "Disabled";
            MultiTargetStatusMessage = gate.Reason;
            _diagnostics?.Add(DiagnosticsCategories.MultiTarget, "Multi-target start blocked: " + gate.Reason);
            return;
        }
        try
        {
            await _multiTarget.StartAsync(_settings.Current);
            _multiTargetWatchdog.StallWindow = EffectiveStallWindow(_settings.Current.MultiTargetIntervalSeconds);
            _multiTargetWatchdog.SetRunning(true);
            MultiTargetState = "Running";
            _ = SeedMultiTargetHistoryAsync();
            MultiTargetStatusMessage = LocalizationService.Get(
                "Str.Vm.Monitoring.MultiTargetStarted", "Multi-target monitoring started.");
            _diagnostics?.Add(DiagnosticsCategories.MultiTarget, "Multi-target monitor started.");
        }
        catch (Exception ex)
        {
            MultiTargetState = "Error";
            MultiTargetStatusMessage = string.Format(CultureInfo.CurrentCulture, 
                LocalizationService.Get("Str.Vm.Monitoring.MultiTargetError", "Multi-target monitor: {0}"), ex.Message);
            _diagnostics?.Add(DiagnosticsCategories.MultiTarget, "Multi-target start failed: " + ex.Message);
            _notifier.ShowToast(MultiTargetStatusMessage, "Warning");
        }
    }

    /// <summary>Applies freshly saved settings to a RUNNING/PAUSED multi-target
    /// session (v2.6.0): the monitor is restarted with the new target set and
    /// interval (or left stopped when the new settings disable it / leave no
    /// usable target, with the gate's reason shown), the grid is re-seeded
    /// from the saved settings, and the outcome is surfaced in
    /// <see cref="MultiTargetStatusMessage"/> and the status bar so the user
    /// can see the apply happened.</summary>
    private async Task ApplyMultiTargetSettingsAsync()
    {
        bool applied;
        try
        {
            applied = await _multiTarget.ApplySettingsAsync(_settings.Current);
        }
        catch (Exception ex)
        {
            MultiTargetState = "Error";
            MultiTargetStatusMessage = string.Format(CultureInfo.CurrentCulture,
                LocalizationService.Get("Str.Vm.Monitoring.MultiTargetError", "Multi-target monitor: {0}"), ex.Message);
            _diagnostics?.Add(DiagnosticsCategories.MultiTarget, "Multi-target settings apply failed: " + ex.Message);
            _notifier.ShowToast(MultiTargetStatusMessage, "Warning");
            return;
        }
        if (!applied)
        {
            // The session ended between the save and this callback landing on
            // the UI thread: fall back to the stopped-session behaviour.
            SeedMultiTargetRows();
            RefreshMultiTargetStatusMessage();
            return;
        }
        SeedMultiTargetRows();
        if (_multiTarget.State == MonitoringState.Stopped)
        {
            // Applied by stopping: the new settings disable multi-target
            // monitoring or leave no usable target — the gate names the reason.
            MultiTargetState = "Disabled";
            MultiTargetStatusMessage = MultiTargetGate.Evaluate(_settings.Current).Reason;
            _diagnostics?.Add(DiagnosticsCategories.MultiTarget,
                "Multi-target settings applied: session stopped (" + MultiTargetStatusMessage + ")");
        }
        else
        {
            MultiTargetState = _multiTarget.State.ToString();
            MultiTargetStatusMessage = LocalizationService.Get(
                "Str.Vm.Monitoring.MultiTargetSettingsApplied",
                "Multi-target settings applied — monitoring restarted with the new targets and interval.");
            _diagnostics?.Add(DiagnosticsCategories.MultiTarget,
                "Multi-target settings applied: session restarted with the saved targets/interval.");
        }
        _notifier.SetStatus(MultiTargetStatusMessage);
    }

    /// <summary>Starts ONLY the multi-target monitor (v2.2.0), decoupled from the
    /// monitoring engine: the grid no longer depends on the engine Start
    /// succeeding, and the engine no longer depends on this.</summary>
    [RelayCommand]
    public async Task StartMultiTargetOnlyAsync() => await StartMultiTargetCoreAsync();

    /// <summary>Stops ONLY the multi-target monitor (v2.2.0); the engine is untouched.</summary>
    [RelayCommand]
    public async Task StopMultiTargetOnlyAsync()
    {
        await _multiTarget.StopAsync();
        MultiTargetState = "Stopped";
        MultiTargetStatusMessage = LocalizationService.Get(
            "Str.Vm.Monitoring.MultiTargetStopped", "Multi-target monitoring stopped.");
        _diagnostics?.Add(DiagnosticsCategories.MultiTarget, "Multi-target monitor stopped.");
    }

    public ObservableCollection<EventRow> Events { get; } = [];
    private readonly List<MonitorSampleModel> _recentSamples = [];

    [RelayCommand]
    private async Task StartAsync()
    {
        if (IsRunning) return;
        // The active monitoring profile (if any) overrides targets, thresholds
        // and — when it sets one — the interval; otherwise the typed interval wins.
        var config = MonitoringProfiles.Resolve(_settings.Current);
        int interval;
        if (config.IntervalSeconds is { } profileInterval)
        {
            interval = profileInterval;
            IntervalText = profileInterval.ToString(CultureInfo.CurrentCulture);
        }
        else if (!TryGetIntervalSeconds(out interval))
        {
            _notifier.ShowToast(LocalizationService.Get("Str.Vm.Monitoring.InvalidInterval",
                "Enter a valid interval between 1 and 3600 seconds."), "Warning");
            return;
        }
        LatencySeries.Clear(); LossSeries.Clear(); JitterSeries.Clear();
        DnsSeries.Clear(); HttpSeries.Clear(); QualitySeries.Clear();
        Events.Clear(); ActiveAnomalies.Clear(); OnPropertyChanged(nameof(HasNoActiveAnomalies));
        RootCauseHintText = ""; _lastSample = null;
        SampleCount = 0; AvailabilityPercent = 100; AvgLatency = 0; StabilityScore = 0;
        // A profile gateway (v1.9.0) wins over the typed gateway field.
        var gateway = config.GatewayTarget
            ?? (string.IsNullOrWhiteSpace(GatewayTarget) ? null : GatewayTarget.Trim());
        // v2.3.0: warn (never block) when the gateway target cannot be a LAN
        // gateway — session_19 measured youtube.com twice and warned on it.
        _gatewayPlausibilityWarned = false;
        _recentGatewayMs.Clear(); _recentInternetMs.Clear();
        WarnIfGatewayTargetProblematic(gateway, config.InternetHost);
        try
        {
            _sessionId = await _sessions.CreateSessionAsync($"Monitor {DateTime.Now:yyyy-MM-dd HH:mm}", "monitor",
                gateway is null ? "Gateway: auto" : $"Gateway: {gateway}");
        }
        catch (Exception ex)
        {
            // v2.3.0 (Task 3): a failing session store used to fault this relay
            // command with no record anywhere; record it and do not start the
            // engine against a session that does not exist.
            _diagnostics?.Add("Monitoring", "Monitoring session creation failed: " + ex.Message);
            // Plain text (no new dictionary key in this sweep): the toast is
            // new UI for a path that previously showed nothing at all.
            _notifier.ShowToast($"Monitoring could not start: the session could not be created ({ex.Message}).", "Warning");
            return;
        }
        try
        {
            await _engine.StartAsync(gateway,
                interval, config.LatencyWarningMs, config.LossWarningPercent,
                config.JitterWarningMs, _sessionId,
                new ProbeTargets
                {
                    InternetHost = config.InternetHost,
                    DnsName = config.DnsName,
                    HttpUrl = config.HttpUrl
                },
                alertRepeatMinutes: _settings.Current.AlertRepeatMinutes,
                alertsSuppressed: ts => MaintenanceSchedule.IsSuppressed(
                    TimeZoneInfo.ConvertTime(ts, TimeZoneInfo.Local), _settings.Current.MaintenanceWindows));
            // v2.9.0 (Part 0, item 1): remember the exact start arguments
            // so the watchdog can restart a silently-dead loop on its
            // own, and arm the watchdog with an interval-aware window.
            _lastEngineStart = new EngineStartArgs(gateway, interval,
                config.LatencyWarningMs, config.LossWarningPercent, config.JitterWarningMs,
                new ProbeTargets
                {
                    InternetHost = config.InternetHost,
                    DnsName = config.DnsName,
                    HttpUrl = config.HttpUrl
                },
                _settings.Current.AlertRepeatMinutes,
                ts => MaintenanceSchedule.IsSuppressed(
                    TimeZoneInfo.ConvertTime(ts, TimeZoneInfo.Local), _settings.Current.MaintenanceWindows));
            _engineWatchdog.StallWindow = EffectiveStallWindow(interval);
            _engineWatchdog.SetRunning(true);
            _notifier.ShowToast(config.FromProfile
                ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Monitoring.StartedProfile",
                    "Monitoring started (interval {0} s, profile '{1}')."), interval, config.ProfileName)
                : string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Monitoring.Started",
                    "Monitoring started (interval {0} s)."), interval), "Good");
        }
        catch (InvalidOperationException ex)
        {
            _diagnostics?.Add("Monitoring", "Monitoring start failed: " + ex.Message);
            _notifier.ShowToast(ex.Message, "Warning");
        }
        // v2.2.0: multi-target starts independently of the engine outcome — an
        // engine failure must not suppress it (and its own gate/failure handling
        // never throws back into this command).
        await StartMultiTargetAsync();
    }

    [RelayCommand] private void Pause() { _engine.Pause(); _multiTarget.Pause(); if (MultiTargetState == "Running") MultiTargetState = "Paused"; }
    [RelayCommand] private void Resume() { _engine.Resume(); _multiTarget.Resume(); if (MultiTargetState == "Paused") MultiTargetState = "Running"; }
    [RelayCommand] public async Task StopAsync()
    {
        _engineWatchdog.SetRunning(false);
        _multiTargetWatchdog.SetRunning(false);
        var multiWasActive = MultiTargetState is "Running" or "Paused";
        await _multiTarget.StopAsync();
        // Only a monitor that was actually running becomes "Stopped"; a Disabled
        // or Error state keeps its diagnostic (and its reason) visible (v2.2.0).
        if (multiWasActive) MultiTargetState = "Stopped";
        await _engine.StopAsync();
        if (_sessionId > 0)
        {
            var availability = SampleCount == 0 ? 0 : AvailabilityPercent;
            try
            {
                await _sessions.CompleteSessionAsync(_sessionId, (int)Math.Round(StabilityScore), $"Samples: {SampleCount}; availability {availability:F1}%");
                _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Monitoring.StoppedSession",
                    "Monitoring stopped — session saved (id {0})."), _sessionId), "Informational");
            }
            catch (Exception ex)
            {
                // v2.3.0 (Task 3): a failing explicit close used to fault this
                // relay command silently. It is recorded now; the engine has
                // already closed the session itself on loop exit, and any
                // still-open session is recovered at the next startup.
                _diagnostics?.Add("Monitoring", $"Monitoring session close (id {_sessionId}) failed: " + ex.Message);
            }
            _sessionId = 0;
        }
    }

    /// <summary>Exports the current monitoring snapshot as JSON into Exports/Test_…/Monitoring/.</summary>
    [RelayCommand]
    private async Task ExportAsync()
    {
        try
        {
            var run = OutputPaths.NewRunFolder(configuredRoot: _settings.Current.ReportDirectory);
            var file = Path.Combine(OutputPaths.EnsureSection(run, ExportSection.Monitoring),
                $"monitoring_{DateTime.Now:yyyyMMdd_HHmmss}.json");
            var snapshot = new
            {
                generatedAt = DateTime.Now,
                state = State,
                sampleCount = SampleCount,
                availabilityPercent = Math.Round(AvailabilityPercent, 2),
                avgLatencyMs = Math.Round(AvgLatency, 2),
                stabilityScore = Math.Round(StabilityScore, 1),
                gateway = string.IsNullOrWhiteSpace(GatewayTarget) ? "auto" : GatewayTarget.Trim(),
                series = new Dictionary<string, object>
                {
                    ["latencyMs"] = SeriesToArray(LatencySeries),
                    ["lossPercent"] = SeriesToArray(LossSeries),
                    ["jitterMs"] = SeriesToArray(JitterSeries),
                    ["dnsMs"] = SeriesToArray(DnsSeries),
                    ["httpMs"] = SeriesToArray(HttpSeries)
                },
                events = Events.Select(e => new { e.Time, e.Severity, e.Category, e.Message })
            };
            await System.IO.File.WriteAllTextAsync(file, System.Text.Json.JsonSerializer.Serialize(snapshot,
                IndentedJsonOptions));
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Monitoring.Exported",
                "Monitoring snapshot exported: {0}"), OutputPaths.RelativeToExportsRoot(run, configuredRoot: _settings.Current.ReportDirectory)), "Good");
            OutputPaths.Reveal(run);
        }
        catch (Exception ex)
        {
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Monitoring.ExportFailed",
                "Export failed: {0}"), ex.Message), "Critical");
        }
    }

    private static object SeriesToArray(TimeSeriesBuffer buffer)
    {
        var snap = buffer.SnapshotArray();
        return snap.Select(p => new { time = p.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture), value = Math.Round(p.Value, 3) });
    }

    // ── v2.9.0 (Part 0, item 1): watchdog plumbing ─────────────────────

    /// <summary>The watchdog window for a sample-based pipeline: the
    /// configured window, floored at twice the probe interval plus the
    /// worst-case probe budget (~10 s), so a healthy slow cadence — and
    /// the wait between samples — can never look like a stall.</summary>
    private TimeSpan EffectiveStallWindow(int intervalSeconds)
    {
        var configured = TimeSpan.FromSeconds(Math.Clamp(_settings.Current.PipelineStallWindowSeconds, 1, 600));
        var floor = TimeSpan.FromSeconds(2d * Math.Max(1, intervalSeconds) + 10);
        return configured > floor ? configured : floor;
    }

    private void RecordWatchdogStall(PipelineStallInfo info)
    {
        var text = string.Format(CultureInfo.CurrentCulture,
            "Watchdog: {0} produced nothing for {1:0} s while running — restarting the pipeline.",
            info.Pipeline, info.StalledFor.TotalSeconds);
        _diagnostics?.Add("Monitoring", text);
        _health?.RecordWatchdogEvent(string.Format(CultureInfo.CurrentCulture,
            "{0:HH:mm:ss} — {1}", DateTime.Now, text));
    }

    private void OnWatchdogTick(object? sender, EventArgs e)
    {
        _engineWatchdog.ReportProgress(System.Threading.Interlocked.Read(ref _engineSamplesProduced));
        var engineAction = _engineWatchdog.Evaluate();
        if (engineAction != PipelineStallAction.None)
            _ = HandleEngineWatchdogAsync(engineAction);
        _multiTargetWatchdog.ReportProgress(System.Threading.Interlocked.Read(ref _multiTargetSamplesProduced));
        var multiAction = _multiTargetWatchdog.Evaluate();
        if (multiAction != PipelineStallAction.None)
            _ = HandleMultiTargetWatchdogAsync(multiAction);
    }

    private async Task HandleEngineWatchdogAsync(PipelineStallAction action)
    {
        if (action == PipelineStallAction.GiveUp)
        {
            _diagnostics?.Add("Monitoring",
                "Watchdog: Live Monitoring kept stalling after repeated restarts; automatic restart is off until monitoring is restarted manually.");
            _health?.RecordWatchdogEvent(string.Format(CultureInfo.CurrentCulture,
                "{0:HH:mm:ss} — Watchdog gave up on Live Monitoring after repeated stalls.", DateTime.Now));
            return;
        }
        if (_watchdogRestartInFlight || _lastEngineStart is null)
        {
            _engineWatchdog.ReportRestarted(false);
            return;
        }
        _watchdogRestartInFlight = true;
        try
        {
            var args = _lastEngineStart;
            await _engine.StopAsync();
            // The engine closed the stalled session on loop exit; the
            // restarted loop runs under a fresh session so session
            // accounting stays exact. The charts and counters are NOT
            // reset — data continuity is the point of the self-heal.
            _sessionId = await _sessions.CreateSessionAsync(
                $"Monitor {DateTime.Now:yyyy-MM-dd HH:mm} (watchdog restart)", "monitor",
                args.Gateway is null ? "Gateway: auto" : $"Gateway: {args.Gateway}");
            await _engine.StartAsync(args.Gateway, args.IntervalSeconds,
                args.LatencyWarningMs, args.LossWarningPercent, args.JitterWarningMs,
                _sessionId, args.Targets,
                alertRepeatMinutes: args.AlertRepeatMinutes, alertsSuppressed: args.AlertsSuppressed);
            var recovered = _engine.State == MonitoringState.Running;
            _engineWatchdog.ReportRestarted(recovered);
            _health?.RecordWatchdogEvent(string.Format(CultureInfo.CurrentCulture,
                "{0:HH:mm:ss} — Watchdog restarted Live Monitoring after a stall{1}.",
                DateTime.Now, recovered ? "" : " (restart failed)"), wasRestart: true);
        }
        catch (Exception ex)
        {
            _engineWatchdog.ReportRestarted(false);
            _diagnostics?.Add("Monitoring",
                $"Watchdog restart of Live Monitoring faulted: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _watchdogRestartInFlight = false;
        }
    }

    private async Task HandleMultiTargetWatchdogAsync(PipelineStallAction action)
    {
        if (action == PipelineStallAction.GiveUp)
        {
            _diagnostics?.Add(DiagnosticsCategories.MultiTarget,
                "Watchdog: multi-target monitoring kept stalling after repeated restarts; automatic restart is off until it is restarted manually.");
            _health?.RecordWatchdogEvent(string.Format(CultureInfo.CurrentCulture,
                "{0:HH:mm:ss} — Watchdog gave up on multi-target monitoring after repeated stalls.", DateTime.Now));
            return;
        }
        if (_watchdogRestartInFlight)
        {
            _multiTargetWatchdog.ReportRestarted(false);
            return;
        }
        _watchdogRestartInFlight = true;
        try
        {
            await _multiTarget.StopAsync();
            MultiTargetState = "Stopped";
            await StartMultiTargetCoreAsync();
            var recovered = _multiTarget.State == MonitoringState.Running;
            _multiTargetWatchdog.ReportRestarted(recovered);
            _health?.RecordWatchdogEvent(string.Format(CultureInfo.CurrentCulture,
                "{0:HH:mm:ss} — Watchdog restarted multi-target monitoring after a stall{1}.",
                DateTime.Now, recovered ? "" : " (restart failed)"), wasRestart: true);
        }
        catch (Exception ex)
        {
            _multiTargetWatchdog.ReportRestarted(false);
            _diagnostics?.Add(DiagnosticsCategories.MultiTarget,
                $"Watchdog restart of multi-target monitoring faulted: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _watchdogRestartInFlight = false;
        }
    }

    private void OnSample(object? sender, MonitorSampleModel sample)
    {
        // v2.9.0 (Part 0, item 1): production is counted HERE, on the
        // engine thread, before any UI marshaling — the watchdog watches
        // production, so UI-thread starvation can neither masquerade as
        // a dead engine nor hide a live one.
        System.Threading.Interlocked.Increment(ref _engineSamplesProduced);
        if (IsViewActive)
        {
            // Samples arrive at most once per second (the minimum interval
            // is 1 s), so one async UI update per sample is already the
            // coalesced rate; InvokeAsync only removes the block on the
            // engine loop (FIFO order per priority is preserved).
            _ = App.Current.Dispatcher.InvokeAsync(() =>
            {
                try { ApplySample(sample); }
                catch (Exception ex)
                {
                    _diagnostics?.Add("Monitoring",
                        $"Sample display update faulted: {ex.GetType().Name}: {ex.Message}");
                }
            });
        }
        else
        {
            // v2.9.0 (Part 0, item 2): hidden section — record the sample
            // with no dispatcher marshaling at all. The series buffers
            // are thread-safe and no view is bound while the page is
            // unloaded; the page renders the accumulated state on return.
            try { ApplySample(sample); }
            catch (Exception ex)
            {
                _diagnostics?.Add("Monitoring",
                    $"Sample record faulted: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private void ApplySample(MonitorSampleModel sample)
    {
        _lastSample = sample;
        SampleCount++;
        LatencySeries.Add(sample.Timestamp, sample.InternetMs ?? 0);
        LossSeries.Add(sample.Timestamp, sample.LossPercent ?? 0);
        if (sample.JitterMs.HasValue) JitterSeries.Add(sample.Timestamp, sample.JitterMs.Value);
        if (sample.DnsMs.HasValue) DnsSeries.Add(sample.Timestamp, sample.DnsMs.Value);
        if (sample.HttpMs.HasValue) HttpSeries.Add(sample.Timestamp, sample.HttpMs.Value);

        var upSamples = (AvailabilityPercent / 100.0) * (SampleCount - 1);
        AvailabilityPercent = SampleCount == 0 ? 100 : (upSamples + (sample.InternetUp ? 1 : 0)) * 100.0 / SampleCount;
        if (sample.InternetMs.HasValue)
            AvgLatency = AvgLatency == 0 ? sample.InternetMs.Value : (AvgLatency * 0.9 + sample.InternetMs.Value * 0.1);
        _recentSamples.Add(sample);
        if (_recentSamples.Count > 300) _recentSamples.RemoveAt(0);
        StabilityScore = Analytics.StabilityCalculator.Compute(_recentSamples);

        // v2.3.0 runtime plausibility hint: once per run, when the recent
        // gateway samples are far above a LAN hop AND track the Internet
        // samples, the "gateway" is an Internet path measured twice.
        // Warning surface only — engine alert logic is untouched. The
        // toast only fires while the section is visible (ApplySample can
        // run on the engine thread while hidden).
        if (!_gatewayPlausibilityWarned)
        {
            _recentGatewayMs.Add(sample.GatewayMs);
            _recentInternetMs.Add(sample.InternetMs);
            if (_recentGatewayMs.Count > 20) { _recentGatewayMs.RemoveAt(0); _recentInternetMs.RemoveAt(0); }
            if (GatewayTargetClassifier.LooksLikeSamePath(_recentGatewayMs, _recentInternetMs)
                && GatewayTargetClassifier.Median(_recentGatewayMs) is { } gatewayMedian)
            {
                _gatewayPlausibilityWarned = true;
                GatewayWarning = LocalizedPlausibilityWarning(gatewayMedian);
                _diagnostics?.Add("Monitoring", "Gateway plausibility warning: " + GatewayWarning);
                if (IsViewActive) _notifier.ShowToast(GatewayWarning, "Warning");
            }
        }
    }

    private void OnAlert(object? sender, NetworkEvent e)
    {
        _ = App.Current.Dispatcher.InvokeAsync(() =>
        {
          try
          {
            Events.Insert(0, new EventRow(e.Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture), e.SeverityName, e.CategoryName, e.Message));
            while (Events.Count > 100) Events.RemoveAt(Events.Count - 1);
            _notifier.ShowToast(e.Message, e.SeverityName);
            // v2.6.0 (Phase 2): an outage (gateway/Internet down) also
            // refreshes the root-cause hint from the latest signals.
            if (e.Severity == EventSeverity.Critical
                && e.Category is EventCategory.Connectivity or EventCategory.Gateway)
                _ = RefreshRootCauseHintAsync();
          }
          catch (Exception ex)
          {
              _diagnostics?.Add("Monitoring",
                  $"Alert display update faulted: {ex.GetType().Name}: {ex.Message}");
          }
        });
    }

    // ── v2.6.0 (Phase 2): live anomalies + root-cause hint ─────────────────

    /// <summary>Currently active anomalies (opened and not yet recovered),
    /// one row per target+kind, shown on the Live Monitoring page.</summary>
    public ObservableCollection<AnomalyRow> ActiveAnomalies { get; } = [];

    /// <summary>True when no anomaly is active; drives the empty label.</summary>
    public bool HasNoActiveAnomalies => ActiveAnomalies.Count == 0;

    /// <summary>Localized root-cause prose for the most recent anomaly or
    /// outage, rendered from <see cref="RootCauseHint"/> structured data.
    /// Empty until the first anomaly/outage.</summary>
    [ObservableProperty] private string _rootCauseHintText = "";

    private void OnAnomaly(object? sender, AnomalyRecord record)
    {
        _ = App.Current.Dispatcher.InvokeAsync(() =>
        {
            var existing = ActiveAnomalies.FirstOrDefault(r =>
                string.Equals(r.Target, record.Target, StringComparison.OrdinalIgnoreCase) && r.Kind == record.Kind);
            if (record.IsActive)
            {
                var row = existing ?? new AnomalyRow { Target = record.Target, Kind = record.Kind };
                row.KindLabel = LocalizedAnomalyKind(record.Kind);
                row.Severity = record.Severity.ToString();
                row.ObservedValue = record.ObservedValue;
                var unit = AnomalyPresentation.Unit(record.Kind);
                row.ObservedText = string.Format(CultureInfo.CurrentCulture, "{0:F1}{1}", record.ObservedValue, unit);
                row.BaselineText = string.Format(CultureInfo.CurrentCulture, "{0:F1}{1}", record.BaselineMean, unit);
                row.StartedText = record.StartedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
                if (existing is null) ActiveAnomalies.Insert(0, row);
                OnPropertyChanged(nameof(HasNoActiveAnomalies));
                // In-app alert path: the same Events list + toast the
                // engine's threshold alerts use in OnAlert. The notification +
                // desktop/sound half of the pipeline is wired once in
                // App.xaml.cs (AnomalyRaised -> NotificationService), like
                // every other real alert — no parallel pipeline here.
                var message = LocalizedAnomalyMessage(record);
                Events.Insert(0, new EventRow(record.StartedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture),
                    record.Severity.ToString(), record.Kind.ToString(), message));
                while (Events.Count > 100) Events.RemoveAt(Events.Count - 1);
                _notifier.ShowToast(message, record.Severity.ToString());
                _ = RefreshRootCauseHintAsync();
            }
            else
            {
                if (existing is not null) ActiveAnomalies.Remove(existing);
                OnPropertyChanged(nameof(HasNoActiveAnomalies));
                var recovered = string.Format(CultureInfo.CurrentCulture,
                    LocalizationService.Get("Str.Anomaly.Recovered", "Anomaly recovered on {0}: {1}."),
                    record.Target, LocalizedAnomalyKind(record.Kind));
                Events.Insert(0, new EventRow((record.EndedAt ?? record.StartedAt).ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture),
                    "Informational", record.Kind.ToString(), recovered));
                while (Events.Count > 100) Events.RemoveAt(Events.Count - 1);
            }
        });
    }

    private static string LocalizedAnomalyKind(AnomalyKind kind) => kind switch
    {
        AnomalyKind.SustainedLatencyElevation => LocalizationService.Get("Str.Anomaly.Kind.SustainedLatencyElevation", "Sustained latency elevation"),
        AnomalyKind.JitterElevation => LocalizationService.Get("Str.Anomaly.Kind.JitterElevation", "Jitter elevation"),
        AnomalyKind.LossBurst => LocalizationService.Get("Str.Anomaly.Kind.LossBurst", "Loss burst"),
        AnomalyKind.DnsSlowdown => LocalizationService.Get("Str.Anomaly.Kind.DnsSlowdown", "DNS slowdown"),
        AnomalyKind.ThroughputCollapse => LocalizationService.Get("Str.Anomaly.Kind.ThroughputCollapse", "Throughput collapse"),
        _ => kind.ToString()
    };

    private static string LocalizedAnomalyMessage(AnomalyRecord record)
    {
        try
        {
            return string.Format(CultureInfo.CurrentCulture,
                LocalizationService.Get("Str.Anomaly.Opened", "Anomaly on {0}: {1} — observed {2:F1}{3} vs baseline {4:F1}{3}."),
                record.Target, LocalizedAnomalyKind(record.Kind), record.ObservedValue,
                AnomalyPresentation.Unit(record.Kind), record.BaselineMean);
        }
        catch (FormatException)
        {
            return AnomalyEventFactory.ToNetworkEvent(record).Message;
        }
    }

    /// <summary>Builds the root-cause signals from the best available current
    /// state (latest engine sample, the multi-target mass-outage verdict and
    /// the learned gateway/Internet baselines) and renders the hint as
    /// localized prose. Best-effort: any failure leaves the previous hint.</summary>
    private async Task RefreshRootCauseHintAsync()
    {
        try
        {
            double? gatewayBaseline = null, internetBaseline = null;
            if (_baselineProvider is not null)
            {
                gatewayBaseline = (await _baselineProvider.GetBaselineAsync("gateway"))?.Get(BaselineMetric.LatencyMs)?.Mean;
                internetBaseline = (await _baselineProvider.GetBaselineAsync("internet"))?.Get(BaselineMetric.LatencyMs)?.Mean;
            }
            var sample = _lastSample;
            var signals = new RootCauseSignals(
                GatewayUp: sample?.GatewayUp, InternetUp: sample?.InternetUp,
                GatewayLatencyMs: sample?.GatewayMs, InternetLatencyMs: sample?.InternetMs,
                DnsOk: sample?.DnsOk, DnsMs: sample?.DnsMs,
                HttpOk: sample?.HttpOk, MassOutage: _multiTarget.OutageCorrelator.InOutage,
                GatewayBaselineMs: gatewayBaseline, InternetBaselineMs: internetBaseline,
                PacketLossPercent: sample?.LossPercent);
            var hint = RootCauseAnalyzer.Analyze(signals);
            var prose = RootCauseHintRenderer.Format(hint, new RootCauseHintTexts(
                Unknown: LocalizationService.Get("Str.Hint.Unknown", "Not enough evidence yet to name a likely cause."),
                IspOutage: LocalizationService.Get("Str.Hint.IspOutage", "Likely ISP outage — your modem/gateway is responding normally."),
                LocalGatewayProblem: LocalizationService.Get("Str.Hint.LocalGatewayProblem", "Likely a local gateway problem — your modem/router itself is not responding normally."),
                DnsProblem: LocalizationService.Get("Str.Hint.DnsProblem", "Likely a DNS problem — connectivity works, but name resolution is failing or very slow."),
                TargetSpecific: LocalizationService.Get("Str.Hint.TargetSpecific", "Likely specific to this target — your gateway, DNS and other targets look healthy."),
                WifiOrLanSuspect: LocalizationService.Get("Str.Hint.WifiOrLanSuspect", "Your local Wi-Fi/LAN segment looks suspect — gateway latency is far above its usual level."),
                ConfidenceSuffix: LocalizationService.Get("Str.Hint.ConfidenceSuffix", " (confidence {0:F0}%)")),
                CultureInfo.CurrentCulture);
            RootCauseHintText = string.Format(CultureInfo.CurrentCulture,
                LocalizationService.Get("Str.Hint.Prefix", "Likely cause: {0}"), prose);
        }
        catch (Exception ex)
        {
            _diagnostics?.Add("Monitoring", "Root-cause hint failed: " + ex.Message);
        }
    }
}

/// <summary>One active-anomaly row on the Live Monitoring page (v2.6.0,
/// Phase 2): target, localized kind, severity, observed vs baseline.</summary>
public partial class AnomalyRow : ObservableObject
{
    [ObservableProperty] private string _target = "";
    public AnomalyKind Kind { get; set; }
    [ObservableProperty] private string _kindLabel = "";
    [ObservableProperty] private string _severity = "";
    [ObservableProperty] private string _observedText = "";
    /// <summary>v2.9.0 (Part A): numeric observed value behind
    /// <see cref="ObservedText"/> for correct grid sorting.</summary>
    [ObservableProperty] private double _observedValue;
    [ObservableProperty] private string _baselineText = "";
    [ObservableProperty] private string _startedText = "";

    public string SeverityColor => Severity switch
    {
        "Critical" => "#E26666",
        "Warning" => "#D9A13B",
        _ => "#93A5BC"
    };

    partial void OnSeverityChanged(string value) => OnPropertyChanged(nameof(SeverityColor));
}


/// <summary>One multi-target grid row (v2.0.0); status drives the cell colour in the page.</summary>
public partial class TargetGridRow : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _host = "";
    [ObservableProperty] private string _group = "";
    [ObservableProperty] private string _status = "Unknown";
    /// <summary>Last probe error for this row (v2.2.0), from the sample outcome —
    /// empty when the last probe produced no error.</summary>
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private string _latencyText = "—";
    /// <summary>v2.9.0 (Part A): the numeric latency behind
    /// <see cref="LatencyText"/> — the grid's latency column sorts by
    /// this (SortMemberPath), not by the formatted text.</summary>
    [ObservableProperty] private double? _lastLatencyMs;
    [ObservableProperty] private string _lastChecked = "—";
    /// <summary>Live sparkline geometry (v2.8.0 item 17): the row's last
    /// ~40 latency samples normalized into a 64×18 box by
    /// ChartSeriesMath.Sparkline, rendered by a Polyline in the grid cell.</summary>
    [ObservableProperty] private PointCollection _sparklinePoints = new();

    public string StatusColor => Status switch
    {
        "Ok" => "#37B26C",
        "Warning" => "#D9A13B",
        "Down" => "#E26666",
        _ => "#93A5BC"
    };

    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(StatusColor));
}
