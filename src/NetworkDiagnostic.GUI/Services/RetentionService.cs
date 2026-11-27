using Microsoft.Extensions.Logging;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Infrastructure.Repositories;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Periodic history retention (v2.7.0, Phase 2 §2.8): the retention purge
/// used to run exactly once at startup, so a long-running app accumulated
/// history until the next launch. This service re-runs the same purge
/// every <see cref="Interval"/> while the app runs. Each pass re-reads
/// <see cref="Core.Options.AppSettings.HistoryRetentionDays"/> from the
/// settings service, so a Settings change takes effect on the next pass
/// without a restart (0 = keep everything = the pass is a no-op). A pass
/// purges BOTH record types through their bounded-batch repository
/// methods: sessions (<see cref="ISessionStore.PurgeOlderThanAsync"/>)
/// and network events / anomalies (<see cref="EventRepository.DeleteOlderThanAsync"/>).
/// v2.9.0 (Part C, finding 2): the pass also purges multi-target samples
/// (<see cref="MultiTargetSampleRepository.DeleteOlderThanAsync"/>) —
/// that table gains a row per probe per target around the clock and
/// previously had NO retention path at all, so the database grew
/// without bound.
/// Best-effort like the startup path: failures are recorded in the
/// diagnostics log and swallowed — retention must never disturb the app.
/// </summary>
public sealed class RetentionService : IDisposable
{
    /// <summary>How often the retention pass re-runs while the app runs.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(4);

    private readonly ISettingsService _settings;
    private readonly ISessionStore _sessions;
    private readonly EventRepository _events;
    private readonly MultiTargetSampleRepository? _targetSamples;
    private readonly AppDiagnosticsLog? _diagnostics;
    private readonly ILogger<RetentionService>? _logger;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public RetentionService(ISettingsService settings, ISessionStore sessions,
        EventRepository events, AppDiagnosticsLog? diagnostics = null,
        ILogger<RetentionService>? logger = null,
        MultiTargetSampleRepository? targetSamples = null)
    {
        _settings = settings; _sessions = sessions; _events = events;
        _diagnostics = diagnostics; _logger = logger;
        _targetSamples = targetSamples;
    }

    public bool IsRunning => _loop is { IsCompleted: false };

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        _loop = RunLoopAsync(_cts.Token);
    }

    public async Task StopAsync()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        if (_loop is not null)
        {
            try { await _loop; } catch (OperationCanceledException) { }
        }
        _loop = null;
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _cts?.Dispose(); } catch (ObjectDisposedException) { }
        _cts = null;
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        // PeriodicTimer: the first tick lands one interval after start —
        // the startup purge (App deferred queue) already covered launch.
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
                await RunPassAsync();
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    /// <summary>One retention pass against the CURRENT settings. Internal
    /// so the behaviour stays in one place; the startup path in App calls
    /// the same repository methods directly (it runs before this service
    /// starts).</summary>
    internal async Task RunPassAsync()
    {
        try
        {
            var cutoff = HistoryRetention.ComputeCutoff(
                _settings.Current.HistoryRetentionDays, DateTimeOffset.UtcNow);
            if (cutoff is null) return; // 0 days = keep everything.
            var sessions = await _sessions.PurgeOlderThanAsync(cutoff.Value);
            var events = await _events.DeleteOlderThanAsync(cutoff.Value);
            var targetSamples = _targetSamples is null
                ? 0
                : await _targetSamples.DeleteOlderThanAsync(cutoff.Value);
            if (sessions > 0 || events > 0 || targetSamples > 0)
                _diagnostics?.Add(DiagnosticsCategories.Service,
                    string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"History retention: removed {sessions} session(s), {events} event(s) and {targetSamples} multi-target sample(s) older than {_settings.Current.HistoryRetentionDays} day(s)."));
        }
        catch (Exception ex)
        {
            _diagnostics?.Add(DiagnosticsCategories.Service, "History retention pass failed: " + ex.Message);
            _logger?.LogWarning(ex, "History retention pass failed");
        }
    }
}
