using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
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

    public MonitoringViewModel(MonitoringEngine engine, ISessionStore sessions, ISettingsService settings, IUiNotifier notifier,
        MultiTargetMonitor multiTarget, AppDiagnosticsLog? diagnostics = null, IBaselineProvider? baselineProvider = null,
        IMultiTargetSampleStore? multiTargetSamples = null)
    {
        _engine = engine; _sessions = sessions; _settings = settings; _notifier = notifier;
        _multiTarget = multiTarget;
        _diagnostics = diagnostics;
        _baselineProvider = baselineProvider;
        _multiTargetSamples = multiTargetSamples;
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
    [ObservableProperty] private int _sampleCount;
    [ObservableProperty] private double _availabilityPercent = 100;
    [ObservableProperty] private double _avgLatency;
    [ObservableProperty] private double _stabilityScore;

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
        _ = App.Current.Dispatcher.InvokeAsync(() =>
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
            row.Error = sample.Outcome.Error ?? "";
            row.LatencyText = snapshot.LastLatencyMs is { } ms ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Monitoring.LatencyMs", "{0:F1} ms"), ms) : "—";
            row.LastChecked = snapshot.LastCheckedUtc?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture) ?? "—";
            TrackTargetPoint(row, sample);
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

    /// <summary>The combined multi-target overlay series (item 17): one
    /// series per target, seeded from the persisted sample store and then
    /// extended live by <see cref="OnTargetSample"/>.</summary>
    public IReadOnlyList<TimeSeries> MultiTargetHistory =>
        [.. _targetHistory
            .Where(kv => kv.Value.Count > 0)
            .Select(kv => new TimeSeries(kv.Key.Split('|')[0], [.. kv.Value]))];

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
    public async Task SeedMultiTargetHistoryAsync()
    {
        if (_multiTargetSamples is null) return;
        try
        {
            var series = await _multiTargetSamples.QueryAsync(DateTimeOffset.UtcNow.AddHours(-24), 600);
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
                    // Persisted history precedes anything tracked live.
                    if (_targetHistory.TryGetValue(key, out var live) && live.Count > 0)
                        points.AddRange(live.Where(p => p.Time > points[^1].Time));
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

    private void OnSample(object? sender, MonitorSampleModel sample)
    {
        // Samples arrive at most once per second (the minimum interval is 1 s), so one
        // async UI update per sample is already the coalesced rate; InvokeAsync only
        // removes the block on the engine loop (FIFO order per priority is preserved).
        _ = App.Current.Dispatcher.InvokeAsync(() =>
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
            // Warning surface only — engine alert logic is untouched.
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
                    _notifier.ShowToast(GatewayWarning, "Warning");
                }
            }
        });
    }

    private void OnAlert(object? sender, NetworkEvent e)
    {
        _ = App.Current.Dispatcher.InvokeAsync(() =>
        {
            Events.Insert(0, new EventRow(e.Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture), e.SeverityName, e.CategoryName, e.Message));
            while (Events.Count > 100) Events.RemoveAt(Events.Count - 1);
            _notifier.ShowToast(e.Message, e.SeverityName);
            // v2.6.0 (Phase 2): an outage (gateway/Internet down) also
            // refreshes the root-cause hint from the latest signals.
            if (e.Severity == EventSeverity.Critical
                && e.Category is EventCategory.Connectivity or EventCategory.Gateway)
                _ = RefreshRootCauseHintAsync();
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
