using System.Diagnostics;

namespace NetworkDiagnostic.Network;

/// <summary>
/// Distribution summary of capture-to-display latencies, in milliseconds.
/// Produced by <see cref="PipelineLatencyTracker.Snapshot"/>; an empty
/// window yields all zeros.
/// </summary>
/// <param name="Count">Samples in the window.</param>
/// <param name="AverageMs">Mean latency.</param>
/// <param name="MedianMs">Median latency (average of the two middle samples for even counts).</param>
/// <param name="P95Ms">95th-percentile latency (nearest-rank).</param>
/// <param name="MaxMs">Maximum latency.</param>
public sealed record LatencyStats(long Count, double AverageMs, double MedianMs, double P95Ms, double MaxMs)
{
    /// <summary>Computes the distribution of a set of millisecond samples.</summary>
    public static LatencyStats FromMilliseconds(IReadOnlyList<double> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count == 0) return new LatencyStats(0, 0, 0, 0, 0);
        var sorted = new double[samples.Count];
        for (var i = 0; i < samples.Count; i++) sorted[i] = samples[i];
        Array.Sort(sorted);
        double sum = 0;
        foreach (var value in sorted) sum += value;
        var median = sorted.Length % 2 == 1
            ? sorted[sorted.Length / 2]
            : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2.0;
        var p95Index = Math.Min(sorted.Length - 1, (int)Math.Ceiling(sorted.Length * 0.95) - 1);
        return new LatencyStats(sorted.Length, sum / sorted.Length, median, sorted[p95Index], sorted[^1]);
    }
}

/// <summary>
/// Windowed capture-to-display latency tracker for the Traffic Inspector
/// pipeline (v2.7.0 Phase 0.4). Each decoded packet carries a monotonic
/// capture stamp (<see cref="DecodedPacket.MonotonicCaptureTicks"/>,
/// <see cref="Stopwatch.GetTimestamp"/> ticks taken when the frame reached
/// the capture service); when a consumer (the Inspector view model, a test,
/// the performance harness) reads a snapshot it records the delta to the
/// consume time here. The tracker keeps the most recent
/// <see cref="WindowCapacity"/> deltas in a pre-allocated ring — recording
/// is one array store under a short lock, no allocation — and computes the
/// distribution on demand in <see cref="Snapshot"/> (never on the hot path).
/// Deltas are clamped at zero: a consumer clock read marginally before a
/// stamp must not produce negative latencies.
/// </summary>
public sealed class PipelineLatencyTracker
{
    /// <summary>Samples retained in the rolling window.</summary>
    public const int WindowCapacity = 4096;

    private readonly object _gate = new();
    private readonly long[] _deltas = new long[WindowCapacity];
    private int _head;
    private int _count;
    private long _totalRecorded;

    /// <summary>Total samples recorded since creation (including evicted ones).</summary>
    public long TotalRecorded
    {
        get { lock (_gate) { return _totalRecorded; } }
    }

    /// <summary>Records one latency sample from two monotonic timestamps.
    /// A non-positive <paramref name="captureTicks"/> (packet never stamped)
    /// is ignored.</summary>
    public void Record(long captureTicks, long consumedTicks)
    {
        if (captureTicks <= 0) return;
        var delta = consumedTicks - captureTicks;
        if (delta < 0) delta = 0;
        lock (_gate)
        {
            _deltas[(_head + _count) % WindowCapacity] = delta;
            if (_count < WindowCapacity) _count++;
            else _head = (_head + 1) % WindowCapacity;
            _totalRecorded++;
        }
    }

    /// <summary>Records the latency of one packet consumed at
    /// <paramref name="consumedTicks"/> (Stopwatch ticks).</summary>
    public void RecordPacket(DecodedPacket packet, long consumedTicks)
    {
        ArgumentNullException.ThrowIfNull(packet);
        Record(packet.MonotonicCaptureTicks, consumedTicks);
    }

    /// <summary>Records every stamped packet of a consumed snapshot;
    /// returns how many samples were recorded.</summary>
    public int RecordSnapshot(IReadOnlyList<DecodedPacket> packets, long consumedTicks)
    {
        ArgumentNullException.ThrowIfNull(packets);
        var recorded = 0;
        foreach (var packet in packets)
        {
            if (packet.MonotonicCaptureTicks <= 0) continue;
            Record(packet.MonotonicCaptureTicks, consumedTicks);
            recorded++;
        }
        return recorded;
    }

    /// <summary>The latency distribution over the current window.</summary>
    public LatencyStats Snapshot()
    {
        long[] copy;
        lock (_gate)
        {
            copy = new long[_count];
            for (var i = 0; i < _count; i++) copy[i] = _deltas[(_head + i) % WindowCapacity];
        }
        var milliseconds = new double[copy.Length];
        var ticksToMs = 1000.0 / Stopwatch.Frequency;
        for (var i = 0; i < copy.Length; i++) milliseconds[i] = copy[i] * ticksToMs;
        return LatencyStats.FromMilliseconds(milliseconds);
    }

    /// <summary>Drops all samples (the lifetime counter is preserved).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _head = 0;
            _count = 0;
        }
    }
}
