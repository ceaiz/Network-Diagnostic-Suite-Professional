using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;
using Xunit;

namespace UnitTests;

/// <summary>v1.8.0 continuous traceroute (MTR): per-hop statistics aggregation
/// and the fault-isolated run loop.</summary>
public sealed class ContinuousTracerouteTests
{
    private static TracerouteResult Cycle(params TracerouteHopResult[] hops) =>
        new("target", "IPv4", hops, DateTimeOffset.UtcNow);

    private static TracerouteHopResult Reply(int hop, string address, double ms) =>
        new(hop, address, null, ms, false, "IPv4");

    private static TracerouteHopResult Timeout(int hop) =>
        new(hop, null, null, null, true, "IPv4");

    [Fact]
    public void Accumulator_computes_loss_and_latency_stats()
    {
        var acc = new HopStatisticsAccumulator();
        acc.AddCycle(Cycle(Reply(1, "10.0.0.1", 10), Reply(2, "10.0.0.2", 40)));
        acc.AddCycle(Cycle(Reply(1, "10.0.0.1", 20), Timeout(2)));

        var snap = acc.Snapshot();
        Assert.Equal(2, snap.Count);

        Assert.Equal(2, snap[0].Sent);
        Assert.Equal(2, snap[0].Received);
        Assert.Equal(0, snap[0].LossPercent);
        Assert.Equal(15, snap[0].AverageMs);
        Assert.Equal(10, snap[0].MinMs);
        Assert.Equal(20, snap[0].MaxMs);
        Assert.Equal(20, snap[0].LastMs);

        Assert.Equal(2, snap[1].Sent);
        Assert.Equal(1, snap[1].Received);
        Assert.Equal(50, snap[1].LossPercent);
        Assert.Equal(40, snap[1].AverageMs);
        Assert.Equal("10.0.0.2", snap[1].Address);   // kept from the answering cycle
    }

    [Fact]
    public void Accumulator_keeps_latest_address_when_route_changes()
    {
        var acc = new HopStatisticsAccumulator();
        acc.AddCycle(Cycle(Reply(1, "10.0.0.1", 5)));
        acc.AddCycle(Cycle(Reply(1, "10.0.0.9", 7)));
        var snap = acc.Snapshot();
        Assert.Equal("10.0.0.9", snap[0].Address);
        Assert.Equal(2, snap[0].Sent);
    }

    private sealed class FakeTrace : ITracerouteService
    {
        public int Calls;
        public int FailuresBeforeSuccess;

        public Task<TracerouteResult> TraceAsync(string target, int maxHops, int timeoutMs, CancellationToken ct = default)
        {
            Calls++;
            if (FailuresBeforeSuccess > 0)
            {
                FailuresBeforeSuccess--;
                throw new InvalidOperationException("simulated trace failure");
            }
            return Task.FromResult(Cycle(Reply(1, "10.0.0.1", 12)));
        }
    }

    [Fact]
    public async Task Run_completes_requested_cycles_and_raises_events()
    {
        var fake = new FakeTrace();
        var mtr = new ContinuousTracerouteService(fake);
        var events = 0;
        mtr.CycleCompleted += (_, _) => events++;

        var done = await mtr.RunAsync("target", 20, 1000, 0, 3);

        Assert.Equal(3, done);
        Assert.Equal(3, fake.Calls);
        Assert.Equal(3, events);
        Assert.Equal(3, mtr.Accumulator.Snapshot()[0].Sent);
    }

    [Fact]
    public async Task Run_skips_faulted_cycles_and_continues()
    {
        var fake = new FakeTrace { FailuresBeforeSuccess = 2 };
        var mtr = new ContinuousTracerouteService(fake);
        var faults = 0;
        mtr.Faulted += (_, _) => faults++;

        var done = await mtr.RunAsync("target", 20, 1000, 0, 4);

        Assert.Equal(2, done);          // 2 faulted attempts skipped, 2 completed
        Assert.Equal(4, fake.Calls);
        Assert.Equal(2, faults);
    }

    [Fact]
    public async Task Run_propagates_cancellation()
    {
        var fake = new FakeTrace();
        var mtr = new ContinuousTracerouteService(fake);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => mtr.RunAsync("target", 20, 1000, 0, 3, cts.Token));
    }
}
