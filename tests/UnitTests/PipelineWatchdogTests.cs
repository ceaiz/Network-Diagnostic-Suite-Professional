using NetworkDiagnostic.Core.Services;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.9.0 (Part 0, item 1): the pipeline watchdog state machine. The
/// clock is fake and driven by the test, so every timing assertion is
/// exact: a running pipeline that stops producing must be restarted
/// after the stall window, a healthy one must never be touched, and a
/// pipeline that keeps dying must eventually be left visibly failed
/// (GiveUp) instead of restart-looping forever.
/// </summary>
public sealed class PipelineWatchdogTests
{
    private sealed class FakeClock
    {
        public DateTimeOffset Now = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        public void Advance(TimeSpan by) => Now += by;
    }

    private static (PipelineWatchdog Watchdog, FakeClock Clock) Create(
        double windowSeconds = 3, int maxRestarts = 3)
    {
        var clock = new FakeClock();
        var watchdog = new PipelineWatchdog("Test pipeline",
            TimeSpan.FromSeconds(windowSeconds), maxRestarts, () => clock.Now);
        return (watchdog, clock);
    }

    [Fact]
    public void HealthyProgress_NeverFires()
    {
        var (watchdog, clock) = Create();
        var stalls = 0;
        watchdog.StallDetected += (_, _) => stalls++;
        watchdog.SetRunning(true);
        long progress = 0;
        for (var i = 0; i < 120; i++)
        {
            progress += 7;
            watchdog.ReportProgress(progress);
            Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
            clock.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal(0, stalls);
        Assert.Equal(0, watchdog.StallCount);
        Assert.Equal(0, watchdog.RestartCount);
    }

    [Fact]
    public void SilencePastWindow_RequestsRestart_AndFiresEventOnce()
    {
        var (watchdog, clock) = Create();
        PipelineStallInfo? seen = null;
        watchdog.StallDetected += (_, info) => seen = info;
        watchdog.SetRunning(true);
        watchdog.ReportProgress(5); // "stops after roughly 5 packets"
        Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
        clock.Advance(TimeSpan.FromSeconds(2.9));
        Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
        clock.Advance(TimeSpan.FromSeconds(0.2));
        Assert.Equal(PipelineStallAction.Restart, watchdog.Evaluate());
        Assert.NotNull(seen);
        Assert.Equal("Test pipeline", seen!.Pipeline);
        Assert.Equal(5, seen.LastProgressValue);
        Assert.Equal(1, watchdog.StallCount);
        Assert.Equal(1, watchdog.RestartCount);
        // The episode is open until the host reports the restart outcome:
        // evaluating again must not fire a second event or restart.
        Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
        Assert.Equal(1, watchdog.StallCount);
    }

    [Fact]
    public void RepeatedDeaths_EventuallyGiveUp_AndStayVisible()
    {
        var (watchdog, clock) = Create(maxRestarts: 2);
        watchdog.SetRunning(true);
        watchdog.ReportProgress(1);
        // Death #1 → restart.
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(PipelineStallAction.Restart, watchdog.Evaluate());
        watchdog.ReportRestarted(false);
        // Death #2 → restart.
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(PipelineStallAction.Restart, watchdog.Evaluate());
        watchdog.ReportRestarted(false);
        // Death #3 → the cap is exhausted: GiveUp, exactly once.
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(PipelineStallAction.GiveUp, watchdog.Evaluate());
        Assert.True(watchdog.GaveUp);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
        Assert.Equal(2, watchdog.RestartCount);
        Assert.Equal(3, watchdog.StallCount);
    }

    [Fact]
    public void ProgressAfterGiveUp_ResetsTheEpisodeChain()
    {
        var (watchdog, clock) = Create(maxRestarts: 0);
        watchdog.SetRunning(true);
        watchdog.ReportProgress(1);
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(PipelineStallAction.GiveUp, watchdog.Evaluate());
        Assert.True(watchdog.GaveUp);
        // The pipeline comes back to life on its own (or the user fixed
        // the cause): progress clears the gave-up state completely.
        watchdog.ReportProgress(2);
        Assert.False(watchdog.GaveUp);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
    }

    [Fact]
    public void NotRunning_SilenceNeverFires()
    {
        var (watchdog, clock) = Create();
        watchdog.SetRunning(false);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
        Assert.Equal(0, watchdog.StallCount);
    }

    [Fact]
    public void FreshStart_GetsOneFullWindowBeforeAnyStall()
    {
        var (watchdog, clock) = Create();
        watchdog.SetRunning(true);
        // No progress reported yet: the first Evaluate only starts the
        // clock — a slow first packet must not look like a stall.
        Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
        clock.Advance(TimeSpan.FromSeconds(2.9));
        Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
        clock.Advance(TimeSpan.FromSeconds(0.2));
        Assert.Equal(PipelineStallAction.Restart, watchdog.Evaluate());
    }

    [Fact]
    public void SuccessfulRestart_ThenProgress_ResetsConsecutiveCount()
    {
        var (watchdog, clock) = Create(maxRestarts: 3);
        watchdog.SetRunning(true);
        watchdog.ReportProgress(10);
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(PipelineStallAction.Restart, watchdog.Evaluate());
        Assert.Equal(1, watchdog.ConsecutiveRestarts);
        watchdog.ReportRestarted(true);
        watchdog.ReportProgress(11); // the restarted pipeline produces again
        Assert.Equal(0, watchdog.ConsecutiveRestarts);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
    }

    [Fact]
    public void StallWindow_IsClamped()
    {
        var tiny = new PipelineWatchdog("x", TimeSpan.FromMilliseconds(10));
        Assert.Equal(TimeSpan.FromSeconds(1), tiny.StallWindow);
        var huge = new PipelineWatchdog("x", TimeSpan.FromHours(2));
        Assert.Equal(TimeSpan.FromMinutes(10), huge.StallWindow);
    }
}
