using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Scoring;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Feeds the shell's global network health bar (v2.7.0, Phase 2). Keeps a
/// rolling buffer of the live <see cref="MonitoringEngine"/> samples (the
/// engine exposes no history — SampleCollected is the GUI-side seam, the
/// same one MonitoringViewModel uses) and evaluates the current score on
/// demand through the one and only <see cref="IQualityScorer"/>: input
/// assembly lives in <see cref="NetworkHealthInputBuilder"/> (engine
/// samples first, multi-target tracker snapshots as the fallback) and the
/// band mapping in <see cref="HealthBandMapping"/>.
///
/// Honest "No data" rule: when neither monitor is running (both Stopped)
/// or no signal has arrived yet, <see cref="Evaluate"/> returns a null
/// score — stale samples from a finished run are never presented as the
/// current health.
/// </summary>
public sealed class NetworkHealthService
{
    private readonly MonitoringEngine _engine;
    private readonly MultiTargetMonitor _multiTarget;
    private readonly IQualityScorer _scorer;
    private readonly ISettingsService _settings;
    private readonly List<MonitorSampleModel> _samples = [];
    private readonly object _sync = new();

    public NetworkHealthService(MonitoringEngine engine, MultiTargetMonitor multiTarget,
        IQualityScorer scorer, ISettingsService settings)
    {
        _engine = engine;
        _multiTarget = multiTarget;
        _scorer = scorer;
        _settings = settings;
        _engine.SampleCollected += OnSample;
    }

    private void OnSample(object? sender, MonitorSampleModel sample)
    {
        lock (_sync)
        {
            _samples.Add(sample);
            if (_samples.Count > NetworkHealthInputBuilder.MaxEngineSamples)
                _samples.RemoveAt(0);
        }
    }

    /// <summary>Current health: the score (null = no data) and its band.
    /// Cheap — safe to call from a UI timer every few seconds.</summary>
    public (int? Score, HealthBand Band) Evaluate()
    {
        if (_engine.State == MonitoringState.Stopped && _multiTarget.State == MonitoringState.Stopped)
            return (null, HealthBand.NoData);
        List<MonitorSampleModel> snapshot;
        lock (_sync) snapshot = [.. _samples];
        var input = NetworkHealthInputBuilder.Build(snapshot, _multiTarget.Snapshots);
        if (input is null) return (null, HealthBand.NoData);
        var (score, _) = _scorer.Score(input, _settings.Current.ToWeights());
        return (score, HealthBandMapping.ForScore(score));
    }
}
