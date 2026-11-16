using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Time;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Monitoring;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class MonitoringViewModel : ObservableObject
{
    private readonly MonitoringEngine _engine;
    private readonly MultiTargetMonitor _multiTarget;
    private readonly ISessionStore _sessions;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;
    private long _sessionId;

    public MonitoringViewModel(MonitoringEngine engine, ISessionStore sessions, ISettingsService settings, IUiNotifier notifier,
        MultiTargetMonitor multiTarget)
    {
        _engine = engine; _sessions = sessions; _settings = settings; _notifier = notifier;
        _multiTarget = multiTarget;
        _multiTargetEnabled = settings.Current.MultiTargetEnabled;
        _multiTarget.TargetSampleCollected += OnTargetSample;
        _multiTarget.TargetAlertRaised += OnAlert;
        SeedMultiTargetRows();
        _engine.SampleCollected += OnSample;
        _engine.AlertRaised += OnAlert;
        // Engine faults (persistence/subscriber failures) never kill the loop; surface them.
        // Async marshaling: the engine loop never blocks waiting on the UI queue.
        _engine.Faulted += (_, ex) => _ = App.Current.Dispatcher.InvokeAsync(() =>
            _notifier.SetStatus($"Monitoring warning: {ex.GetType().Name} — the loop continues."));
        _engine.StateChanged += (_, state) => _ = App.Current.Dispatcher.InvokeAsync(() =>
        {
            State = state.ToString();
            IsRunning = state != MonitoringState.Stopped;
            StartEnabled = state == MonitoringState.Stopped;
            PauseEnabled = state == MonitoringState.Running;
            ResumeEnabled = state == MonitoringState.Paused;
            StopEnabled = state != MonitoringState.Stopped;
            _notifier.SetStatus($"Monitoring {state.ToString().ToLowerInvariant()}.");
        });
        _intervalText = _settings.Current.MonitorIntervalSeconds.ToString();
    }

    [ObservableProperty] private string _gatewayTarget = "";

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
            if (string.IsNullOrWhiteSpace(IntervalText)) return "Interval in seconds (1–3600).";
            if (!int.TryParse(IntervalText, out var value)) return "Numbers only.";
            if (value < 1 || value > 3600) return "Value must be between 1 and 3600.";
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

    private void SeedMultiTargetRows()
    {
        MultiTargets.Clear();
        foreach (var target in _settings.Current.MonitorTargets ?? [])
        {
            if (target is null || string.IsNullOrWhiteSpace(target.Host)) continue;
            MultiTargets.Add(new TargetGridRow
            {
                Name = string.IsNullOrWhiteSpace(target.Name) ? target.Host : target.Name,
                Host = target.Host,
                Group = target.Group ?? ""
            });
        }
    }

    private void OnTargetSample(object? sender, TargetSample sample)
    {
        _ = App.Current.Dispatcher.InvokeAsync(() =>
        {
            var snapshot = sample.Snapshot;
            var row = MultiTargets.FirstOrDefault(r =>
                string.Equals(r.Name, snapshot.Name, StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                row = new TargetGridRow { Name = snapshot.Name, Host = snapshot.Host, Group = snapshot.Group };
                MultiTargets.Add(row);
            }
            row.Host = snapshot.Host;
            row.Group = snapshot.Group;
            row.Status = snapshot.Status.ToString();
            row.LatencyText = snapshot.LastLatencyMs is { } ms ? $"{ms:F1} ms" : "—";
            row.LastChecked = snapshot.LastCheckedUtc?.ToLocalTime().ToString("HH:mm:ss") ?? "—";
        });
    }

    /// <summary>Starts the multi-target monitor alongside the engine when enabled in settings.</summary>
    private async Task StartMultiTargetAsync()
    {
        MultiTargetEnabled = _settings.Current.MultiTargetEnabled;
        SeedMultiTargetRows();
        if (!MultiTargetEnabled || MultiTargets.Count == 0) { MultiTargetState = "Disabled"; return; }
        try
        {
            await _multiTarget.StartAsync(_settings.Current);
            MultiTargetState = "Running";
        }
        catch (InvalidOperationException ex)
        {
            MultiTargetState = "Error";
            _notifier.ShowToast("Multi-target monitor: " + ex.Message, "Warning");
        }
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
            IntervalText = profileInterval.ToString();
        }
        else if (!TryGetIntervalSeconds(out interval))
        {
            _notifier.ShowToast("Enter a valid interval between 1 and 3600 seconds.", "Warning");
            return;
        }
        LatencySeries.Clear(); LossSeries.Clear(); JitterSeries.Clear();
        DnsSeries.Clear(); HttpSeries.Clear(); QualitySeries.Clear();
        Events.Clear(); SampleCount = 0; AvailabilityPercent = 100; AvgLatency = 0; StabilityScore = 0;
        // A profile gateway (v1.9.0) wins over the typed gateway field.
        var gateway = config.GatewayTarget
            ?? (string.IsNullOrWhiteSpace(GatewayTarget) ? null : GatewayTarget.Trim());
        _sessionId = await _sessions.CreateSessionAsync($"Monitor {DateTime.Now:yyyy-MM-dd HH:mm}", "monitor",
            gateway is null ? "Gateway: auto" : $"Gateway: {gateway}");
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
                ? $"Monitoring started (interval {interval} s, profile '{config.ProfileName}')."
                : $"Monitoring started (interval {interval} s).", "Good");
            await StartMultiTargetAsync();
        }
        catch (InvalidOperationException ex)
        {
            _notifier.ShowToast(ex.Message, "Warning");
        }
    }

    [RelayCommand] private void Pause() { _engine.Pause(); _multiTarget.Pause(); if (MultiTargetState == "Running") MultiTargetState = "Paused"; }
    [RelayCommand] private void Resume() { _engine.Resume(); _multiTarget.Resume(); if (MultiTargetState == "Paused") MultiTargetState = "Running"; }
    [RelayCommand] public async Task StopAsync()
    {
        await _multiTarget.StopAsync();
        MultiTargetState = "Stopped";
        await _engine.StopAsync();
        if (_sessionId > 0)
        {
            var availability = SampleCount == 0 ? 0 : AvailabilityPercent;
            await _sessions.CompleteSessionAsync(_sessionId, (int)Math.Round(StabilityScore), $"Samples: {SampleCount}; availability {availability:F1}%");
            _notifier.ShowToast($"Monitoring stopped — session saved (id {_sessionId}).", "Informational");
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
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            _notifier.ShowToast($"Monitoring snapshot exported:\n{OutputPaths.RelativeToExportsRoot(run, configuredRoot: _settings.Current.ReportDirectory)}", "Good");
            OutputPaths.Reveal(run);
        }
        catch (Exception ex)
        {
            _notifier.ShowToast("Export failed: " + ex.Message, "Critical");
        }
    }

    private static object SeriesToArray(TimeSeriesBuffer buffer)
    {
        var snap = buffer.SnapshotArray();
        return snap.Select(p => new { time = p.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), value = Math.Round(p.Value, 3) });
    }

    private void OnSample(object? sender, MonitorSampleModel sample)
    {
        // Samples arrive at most once per second (the minimum interval is 1 s), so one
        // async UI update per sample is already the coalesced rate; InvokeAsync only
        // removes the block on the engine loop (FIFO order per priority is preserved).
        _ = App.Current.Dispatcher.InvokeAsync(() =>
        {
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
        });
    }

    private void OnAlert(object? sender, NetworkEvent e)
    {
        _ = App.Current.Dispatcher.InvokeAsync(() =>
        {
            Events.Insert(0, new EventRow(e.Timestamp.ToLocalTime().ToString("HH:mm:ss"), e.SeverityName, e.CategoryName, e.Message));
            while (Events.Count > 100) Events.RemoveAt(Events.Count - 1);
            _notifier.ShowToast(e.Message, e.SeverityName);
        });
    }
}


/// <summary>One multi-target grid row (v2.0.0); status drives the cell colour in the page.</summary>
public partial class TargetGridRow : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _host = "";
    [ObservableProperty] private string _group = "";
    [ObservableProperty] private string _status = "Unknown";
    [ObservableProperty] private string _latencyText = "—";
    [ObservableProperty] private string _lastChecked = "—";

    public string StatusColor => Status switch
    {
        "Ok" => "#37B26C",
        "Warning" => "#D9A13B",
        "Down" => "#E26666",
        _ => "#93A5BC"
    };

    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(StatusColor));
}
