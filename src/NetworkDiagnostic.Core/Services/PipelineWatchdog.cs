namespace NetworkDiagnostic.Core.Services;

/// <summary>What a watchdog evaluation decided the host should do.</summary>
public enum PipelineStallAction
{
    /// <summary>Pipeline is healthy (or not running); do nothing.</summary>
    None,
    /// <summary>The pipeline produced nothing for the whole stall window
    /// while running: restart it (the host performs the restart, then calls
    /// <see cref="PipelineWatchdog.ReportRestarted"/>).</summary>
    Restart,
    /// <summary>Consecutive restarts are exhausted: stop restarting and
    /// leave the failure visible (banner/health) instead of churning.</summary>
    GiveUp,
}

/// <summary>One detected stall episode (v2.9.0, Part 0 item 1).</summary>
/// <param name="Pipeline">Watchdog name (e.g. "Live Traffic").</param>
/// <param name="StalledFor">How long the pipeline had been silent when the stall fired.</param>
/// <param name="ConsecutiveRestarts">Restarts already attempted in this episode chain.</param>
/// <param name="LastProgressValue">The last progress counter value ever reported.</param>
/// <param name="At">When the stall was detected (watchdog clock).</param>
public sealed record PipelineStallInfo(
    string Pipeline, TimeSpan StalledFor, int ConsecutiveRestarts, long LastProgressValue, DateTimeOffset At);

/// <summary>
/// v2.9.0 (Part 0, item 1): the capture/pipeline watchdog. The 2.7.x/2.8.0
/// failure mode this kills: a live pipeline (capture, monitoring loop,
/// multi-target loop) silently stops producing — no error, no log, the
/// section sits empty until the app is restarted. The watchdog is a pure
/// state machine driven by its host's existing tick: the host reports a
/// monotonically increasing progress counter (packets produced, samples
/// collected) via <see cref="ReportProgress"/> and calls
/// <see cref="Evaluate"/> on a cadence. When the pipeline is running but
/// the counter has not moved for the whole stall window, Evaluate asks
/// for a restart and raises <see cref="StallDetected"/> (once per
/// episode) so the host can log it and surface it on the health page.
/// Restarts are capped: after <see cref="MaxConsecutiveRestarts"/>
/// consecutive restarts with no intervening progress, Evaluate returns
/// <see cref="PipelineStallAction.GiveUp"/> once and the host leaves the
/// failure visible instead of restart-looping forever. Any real progress
/// resets the episode chain. The clock is injectable so the whole
/// machine is unit-testable without real timers.
/// </summary>
public sealed class PipelineWatchdog
{
    private readonly Func<DateTimeOffset> _clock;
    private bool _running;
    private bool _hasBaseline;
    private long _lastProgressValue;
    private DateTimeOffset _lastProgressAt;
    private bool _episodeActive;
    private bool _gaveUp;

    /// <summary>Creates a watchdog. <paramref name="stallWindow"/> is
    /// clamped to 1 s..10 min; <paramref name="maxConsecutiveRestarts"/>
    /// to 0..10.</summary>
    public PipelineWatchdog(string pipelineName, TimeSpan stallWindow,
        int maxConsecutiveRestarts = 3, Func<DateTimeOffset>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipelineName);
        PipelineName = pipelineName;
        StallWindow = stallWindow;
        MaxConsecutiveRestarts = Math.Clamp(maxConsecutiveRestarts, 0, 10);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Display name of the watched pipeline.</summary>
    public string PipelineName { get; }

    private TimeSpan _stallWindow;

    /// <summary>Silence longer than this (while running) is a stall.
    /// Settable so a settings change applies live; clamped to 1 s..10 min.</summary>
    public TimeSpan StallWindow
    {
        get => _stallWindow;
        set => _stallWindow = value < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1)
            : value > TimeSpan.FromMinutes(10) ? TimeSpan.FromMinutes(10) : value;
    }

    /// <summary>Restart attempts allowed in a row before giving up.</summary>
    public int MaxConsecutiveRestarts { get; }

    /// <summary>Total stall episodes detected since creation.</summary>
    public int StallCount { get; private set; }

    /// <summary>Total restarts the host was asked to perform.</summary>
    public int RestartCount { get; private set; }

    /// <summary>Restarts attempted since the last real progress.</summary>
    public int ConsecutiveRestarts { get; private set; }

    /// <summary>True after the restart cap was hit (until progress resumes
    /// or the pipeline is restarted by the user).</summary>
    public bool GaveUp => _gaveUp;

    /// <summary>When progress was last observed (watchdog clock), if ever.</summary>
    public DateTimeOffset? LastProgressAt => _hasBaseline ? _lastProgressAt : null;

    /// <summary>Raised once per stall episode, at the moment the stall is
    /// first detected (before the host restarts anything).</summary>
    public event EventHandler<PipelineStallInfo>? StallDetected;

    /// <summary>Marks the pipeline running or stopped. Starting (re)arms
    /// the watchdog with a fresh baseline: the pipeline gets one full
    /// stall window to produce its first item before any stall can fire.</summary>
    public void SetRunning(bool running)
    {
        _running = running;
        _hasBaseline = false;
        _episodeActive = false;
        _gaveUp = false;
        ConsecutiveRestarts = 0;
    }

    /// <summary>Reports the pipeline's cumulative progress counter. A
    /// CHANGED value is progress: it refreshes the silence clock and
    /// closes any stall episode. Re-reporting the same value is a no-op.</summary>
    public void ReportProgress(long cumulativeValue)
    {
        if (_hasBaseline && cumulativeValue == _lastProgressValue) return;
        _hasBaseline = true;
        _lastProgressValue = cumulativeValue;
        _lastProgressAt = _clock();
        _episodeActive = false;
        _gaveUp = false;
        ConsecutiveRestarts = 0;
    }

    /// <summary>
    /// Evaluates the current state. Call on the host's tick cadence.
    /// Returns <see cref="PipelineStallAction.Restart"/> when the pipeline
    /// has been silent for the full stall window and restarts remain —
    /// the host must then restart the pipeline and call
    /// <see cref="ReportRestarted"/>. While an episode is open (a restart
    /// was requested but its outcome has not been reported), Evaluate
    /// returns None: the host gets one full window after each restart
    /// before the next decision.
    /// </summary>
    public PipelineStallAction Evaluate()
    {
        if (!_running || _gaveUp) return PipelineStallAction.None;
        var now = _clock();
        if (!_hasBaseline)
        {
            // First evaluation after SetRunning(true): start the clock.
            _hasBaseline = true;
            _lastProgressAt = now;
            return PipelineStallAction.None;
        }
        if (_episodeActive) return PipelineStallAction.None;
        var silentFor = now - _lastProgressAt;
        if (silentFor < StallWindow) return PipelineStallAction.None;

        _episodeActive = true;
        StallCount++;
        var info = new PipelineStallInfo(PipelineName, silentFor, ConsecutiveRestarts, _lastProgressValue, now);
        try { StallDetected?.Invoke(this, info); } catch { /* a faulting subscriber must not break the watchdog */ }
        if (ConsecutiveRestarts >= MaxConsecutiveRestarts)
        {
            _gaveUp = true;
            return PipelineStallAction.GiveUp;
        }
        ConsecutiveRestarts++;
        RestartCount++;
        return PipelineStallAction.Restart;
    }

    /// <summary>
    /// Reports the outcome of a restart the host performed after Evaluate
    /// returned Restart. Success closes the episode and starts a fresh
    /// silence clock (the restarted pipeline gets a full window to
    /// produce). Failure also closes the episode — the next decision comes
    /// after another full silent window, until the restart cap gives up.
    /// </summary>
    public void ReportRestarted(bool success)
    {
        _ = success; // the outcome does not change the bookkeeping: either
        // way the episode closes and a fresh silence clock starts. The
        // restart cap keeps counting across the episode chain until real
        // progress (ReportProgress) resets it.
        _episodeActive = false;
        _lastProgressAt = _clock();
        _hasBaseline = true;
    }
}
