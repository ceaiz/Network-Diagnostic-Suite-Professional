using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Time;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Monitoring;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class MonitoringViewModel : ObservableObject
{
    private readonly MonitoringEngine _engine;
    private readonly ISessionStore _sessions;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;
    private long _sessionId;

    public MonitoringViewModel(MonitoringEngine engine, ISessionStore sessions, ISettingsService settings, IUiNotifier notifier)
    {
        _engine = engine; _sessions = sessions; _settings = settings; _notifier = notifier;
        _engine.SampleCollected += OnSample;
        _engine.AlertRaised += OnAlert;
        _engine.LoopEndedUnexpectedly += (sender, message) => App.Current.Dispatcher.InvokeAsync(() =>
        {
            _notifier.ShowToast($"Monitoring stopped: {message}", "Warning");
        });
        _engine.StateChanged += (_, state) => App.Current.Dispatcher.InvokeAsync(() =>
        {
            State = state.ToString();
            IsRunning = state != MonitoringState.Stopped;
            StartEnabled = state == MonitoringState.Stopped;
            PauseEnabled = state == MonitoringState.Running;
            ResumeEnabled = state == MonitoringState.Paused;
            StopEnabled = state != MonitoringState.Stopped;
            _notifier.SetStatus($"Monitoring {state.ToString().ToLowerInvariant()}.");
        });
    }

    [ObservableProperty] private string _gatewayTarget = "";
    [ObservableProperty] private int _intervalSeconds = 5;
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

    public ObservableCollection<EventRow> Events { get; } = [];
    private readonly List<MonitorSampleModel> _recentSamples = [];

    [RelayCommand]
    private async Task StartAsync()
    {
        if (IsRunning) return;
        LatencySeries.Clear(); LossSeries.Clear(); JitterSeries.Clear();
        DnsSeries.Clear(); HttpSeries.Clear(); QualitySeries.Clear();
        Events.Clear(); SampleCount = 0; AvailabilityPercent = 100; AvgLatency = 0; StabilityScore = 0;
        var s = _settings.Current;
        IntervalSeconds = Math.Clamp(IntervalSeconds <= 0 ? s.MonitorIntervalSeconds : IntervalSeconds, 1, 3600);
        _sessionId = await _sessions.CreateSessionAsync($"Monitor {DateTime.Now:yyyy-MM-dd HH:mm}", "monitor",
            string.IsNullOrWhiteSpace(GatewayTarget) ? "Gateway: auto" : $"Gateway: {GatewayTarget.Trim()}");
        try
        {
            await _engine.StartAsync(string.IsNullOrWhiteSpace(GatewayTarget) ? null : GatewayTarget.Trim(),
                IntervalSeconds, s.LatencyWarningMs, s.LossWarningPercent, s.JitterWarningMs, _sessionId);
            _notifier.ShowToast("Monitoring started.", "Good");
        }
        catch (InvalidOperationException ex)
        {
            _notifier.ShowToast(ex.Message, "Warning");
        }
    }

    [RelayCommand] private void Pause() => _engine.Pause();
    [RelayCommand] private void Resume() => _engine.Resume();
    [RelayCommand] private async Task StopAsync()
    {
        await _engine.StopAsync();
        if (_sessionId > 0)
        {
            var availability = SampleCount == 0 ? 0 : AvailabilityPercent;
            await _sessions.CompleteSessionAsync(_sessionId, (int)Math.Round(StabilityScore), $"Samples: {SampleCount}; availability {availability:F1}%");
            _notifier.ShowToast($"Monitoring stopped — session saved (id {_sessionId}).", "Informational");
            _sessionId = 0;
        }
    }

    private void OnSample(object? sender, MonitorSampleModel sample)
    {
        App.Current.Dispatcher.InvokeAsync(() =>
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
        App.Current.Dispatcher.InvokeAsync(() =>
        {
            Events.Insert(0, new EventRow(e.Timestamp.ToLocalTime().ToString("HH:mm:ss"), e.SeverityName, e.CategoryName, e.Message));
            while (Events.Count > 100) Events.RemoveAt(Events.Count - 1);
            _notifier.ShowToast(e.Message, e.SeverityName);
        });
    }
}
