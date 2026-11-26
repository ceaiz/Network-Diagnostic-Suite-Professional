using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.7.1 regression tests for the capture-loop fault containment. The
/// v2.7.0 failure mode: one exception in per-packet processing faulted
/// the SharpPcap loop task unobserved, IsRunning stayed true, and the
/// Inspector sat permanently empty with no error and no log entry. The
/// guard must (a) never let a per-packet exception escape, (b) count
/// failures and remember the first, (c) reset the consecutive counter on
/// success so intermittent bad packets never stop capture, and (d) only
/// report "stop" after MaxConsecutiveErrors failures in a row.
/// </summary>
public sealed class PacketIngestGuardTests
{
    [Fact]
    public void SuccessfulIngest_ReturnsTrue_AndCountsNothing()
    {
        var guard = new PacketIngestGuard();
        Assert.True(guard.TryRun(() => { }));
        Assert.Equal(0, guard.TotalErrors);
        Assert.Equal(0, guard.ConsecutiveErrors);
        Assert.Null(guard.FirstError);
    }

    [Fact]
    public void ThrowingIngest_DoesNotEscape_IsCounted_AndFirstErrorKept()
    {
        var guard = new PacketIngestGuard();
        Assert.True(guard.TryRun(() => throw new InvalidOperationException("boom-1")));
        Assert.True(guard.TryRun(() => throw new FormatException("boom-2")));
        Assert.Equal(2, guard.TotalErrors);
        Assert.Equal(2, guard.ConsecutiveErrors);
        Assert.Contains("boom-1", guard.FirstError);
    }

    [Fact]
    public void Success_ResetsConsecutive_SoIntermittentFailuresNeverStopCapture()
    {
        var guard = new PacketIngestGuard();
        for (var cycle = 0; cycle < 5; cycle++)
        {
            for (var i = 0; i < PacketIngestGuard.MaxConsecutiveErrors - 1; i++)
                Assert.True(guard.TryRun(() => throw new InvalidOperationException("x")));
            Assert.True(guard.TryRun(() => { }));
            Assert.Equal(0, guard.ConsecutiveErrors);
        }
        Assert.Equal(5 * (PacketIngestGuard.MaxConsecutiveErrors - 1), guard.TotalErrors);
    }

    [Fact]
    public void ConsecutiveFailures_AtThreshold_ReturnFalse_SoCallerStopsVisibly()
    {
        var guard = new PacketIngestGuard();
        for (var i = 0; i < PacketIngestGuard.MaxConsecutiveErrors - 1; i++)
            Assert.True(guard.TryRun(() => throw new InvalidOperationException("x")));
        Assert.False(guard.TryRun(() => throw new InvalidOperationException("x")));
        Assert.Equal(PacketIngestGuard.MaxConsecutiveErrors, guard.ConsecutiveErrors);
    }
}
