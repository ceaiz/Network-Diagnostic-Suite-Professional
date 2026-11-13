using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Monitoring;

/// <summary>Immutable MTR-style statistics for one hop, aggregated over every
/// traceroute cycle observed so far.</summary>
public sealed record HopStatisticsSnapshot(
    int Hop, string? Address, string? Hostname,
    int Sent, int Received, double LossPercent,
    double? LastMs, double? AverageMs, double? MinMs, double? MaxMs);

/// <summary>
/// Accumulates per-hop statistics across repeated traceroute cycles — the
/// aggregation half of an MTR (My Traceroute) view. A hop's Sent count grows
/// once per cycle in which the trace included that hop; Received grows when
/// the hop answered. The address/hostname shown are the most recent non-null
/// values, because a hop's address can change between cycles. Thread-safe.
/// </summary>
public sealed class HopStatisticsAccumulator
{
    private sealed class MutableHop
    {
        public string? Address;
        public string? Hostname;
        public int Sent;
        public int Received;
        public double Sum;
        public double? Last;
        public double? Min;
        public double? Max;
    }

    private readonly Dictionary<int, MutableHop> _hops = [];
    private readonly object _sync = new();

    public void AddCycle(TracerouteResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        lock (_sync)
        {
            foreach (var hop in result.Hops)
            {
                if (!_hops.TryGetValue(hop.Hop, out var m))
                    _hops[hop.Hop] = m = new MutableHop();
                m.Sent++;
                if (hop.Address is not null) m.Address = hop.Address;
                if (hop.Hostname is not null) m.Hostname = hop.Hostname;
                if (!hop.TimedOut && hop.RttMs is { } rtt)
                {
                    m.Received++;
                    m.Sum += rtt;
                    m.Last = rtt;
                    m.Min = m.Min is { } min ? Math.Min(min, rtt) : rtt;
                    m.Max = m.Max is { } max ? Math.Max(max, rtt) : rtt;
                }
            }
        }
    }

    public IReadOnlyList<HopStatisticsSnapshot> Snapshot()
    {
        lock (_sync)
        {
            return [.. _hops.OrderBy(kv => kv.Key).Select(kv =>
            {
                var m = kv.Value;
                var loss = m.Sent == 0 ? 0 : 100.0 * (m.Sent - m.Received) / m.Sent;
                var avg = m.Received == 0 ? (double?)null : m.Sum / m.Received;
                return new HopStatisticsSnapshot(kv.Key, m.Address, m.Hostname,
                    m.Sent, m.Received, loss, m.Last, avg, m.Min, m.Max);
            })];
        }
    }

    public void Clear()
    {
        lock (_sync) _hops.Clear();
    }
}

/// <summary>Raised after each completed traceroute cycle of a continuous run.</summary>
public sealed record MtrCycleEventArgs(int Cycle, IReadOnlyList<HopStatisticsSnapshot> Hops, DateTimeOffset Timestamp);

/// <summary>
/// Continuous traceroute (MTR-style) runner: traces the same target repeatedly
/// and maintains running per-hop statistics via <see cref="Accumulator"/>.
/// A failing cycle is surfaced through <see cref="Faulted"/> and skipped —
/// the run continues until <c>maxCycles</c> attempts were made or the caller
/// cancels. Cancellation propagates as <see cref="OperationCanceledException"/>.
/// </summary>
public sealed class ContinuousTracerouteService
{
    private readonly ITracerouteService _trace;

    public ContinuousTracerouteService(ITracerouteService trace) =>
        _trace = trace ?? throw new ArgumentNullException(nameof(trace));

    public HopStatisticsAccumulator Accumulator { get; } = new();

    public event EventHandler<MtrCycleEventArgs>? CycleCompleted;
    public event EventHandler<Exception>? Faulted;

    /// <summary>Runs up to <paramref name="maxCycles"/> trace cycles and returns
    /// how many completed successfully. <paramref name="intervalSeconds"/> is the
    /// pause between cycles (0 = back-to-back); the pause shrinks by the time the
    /// cycle itself took.</summary>
    public async Task<int> RunAsync(string target, int maxHops, int timeoutMs,
        int intervalSeconds, int maxCycles, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(target))
            throw new ArgumentException("A target is required.", nameof(target));
        maxHops = Math.Clamp(maxHops, 1, 64);
        timeoutMs = Math.Clamp(timeoutMs, 100, 10000);
        intervalSeconds = Math.Clamp(intervalSeconds, 0, 300);
        maxCycles = Math.Clamp(maxCycles, 1, 1000);

        var completed = 0;
        for (var attempt = 1; attempt <= maxCycles; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var started = DateTimeOffset.UtcNow;
            try
            {
                var result = await _trace.TraceAsync(target, maxHops, timeoutMs, ct);
                Accumulator.AddCycle(result);
                completed++;
                try { CycleCompleted?.Invoke(this, new MtrCycleEventArgs(completed, Accumulator.Snapshot(), DateTimeOffset.UtcNow)); }
                catch { /* a faulting subscriber must not kill the run */ }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                try { Faulted?.Invoke(this, ex); }
                catch { /* see above */ }
            }
            if (attempt < maxCycles && intervalSeconds > 0)
            {
                var remaining = TimeSpan.FromSeconds(intervalSeconds) - (DateTimeOffset.UtcNow - started);
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, ct);
            }
        }
        return completed;
    }
}
