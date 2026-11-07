namespace NetworkDiagnostic.Core.Time;

/// <summary>Thread-safe bounded buffer for live chart data.</summary>
public sealed class TimeSeriesBuffer
{
    private readonly object _sync = new();
    private readonly Queue<(DateTimeOffset Time, double Value)> _points = new();
    private readonly int _capacity;

    public TimeSeriesBuffer(int capacity = 5000) => _capacity = Math.Clamp(capacity, 10, 1_000_000);

    public void Add(DateTimeOffset time, double value)
    {
        lock (_sync)
        {
            _points.Enqueue((time, value));
            while (_points.Count > _capacity) _points.Dequeue();
        }
    }

    public (DateTimeOffset[] Times, double[] Values) Snapshot()
    {
        lock (_sync) return ([.. _points.Select(p => p.Time)], [.. _points.Select(p => p.Value)]);
    }

    public (DateTimeOffset Time, double Value)[] SnapshotArray()
    {
        lock (_sync) return [.. _points];
    }

    public int Count { get { lock (_sync) return _points.Count; } }
    public void Clear() { lock (_sync) _points.Clear(); }
}
