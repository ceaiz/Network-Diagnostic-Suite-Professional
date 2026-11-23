namespace NetworkDiagnostic.Network;

/// <summary>
/// Thread-safe capped ring buffer of decoded packets. When full, the oldest
/// entry is overwritten (drop-oldest) and <see cref="DroppedCount"/> increases.
/// Storage is a single pre-allocated array; <see cref="Add"/> performs no
/// allocation beyond storing the caller's entry.
/// </summary>
public sealed class PacketRingBuffer
{
    private readonly DecodedPacket?[] _items;
    private readonly object _gate = new();
    private int _head; // index of the oldest entry
    private int _count;
    private long _dropped;

    /// <summary>Creates a buffer; capacity is clamped to 100..100,000 (default 10,000).</summary>
    public PacketRingBuffer(int capacity = 10_000)
    {
        Capacity = Math.Clamp(capacity, 100, 100_000);
        _items = new DecodedPacket?[Capacity];
    }

    /// <summary>Effective (clamped) capacity.</summary>
    public int Capacity { get; }

    /// <summary>Number of packets dropped because the buffer was full.</summary>
    public long DroppedCount
    {
        get { lock (_gate) { return _dropped; } }
    }

    /// <summary>Current number of stored packets.</summary>
    public int Count
    {
        get { lock (_gate) { return _count; } }
    }

    /// <summary>Adds a packet, overwriting the oldest entry when full.</summary>
    public void Add(DecodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        lock (_gate)
        {
            if (_count < Capacity)
            {
                _items[(_head + _count) % Capacity] = packet;
                _count++;
            }
            else
            {
                _items[_head] = packet;
                _head = (_head + 1) % Capacity;
                _dropped++;
            }
        }
    }

    /// <summary>Returns up to <paramref name="max"/> packets, newest first.</summary>
    public IReadOnlyList<DecodedPacket> Snapshot(int max)
    {
        lock (_gate)
        {
            var take = Math.Clamp(max, 0, _count);
            var result = new DecodedPacket[take];
            for (var i = 0; i < take; i++)
            {
                var index = (_head + _count - 1 - i) % Capacity;
                result[i] = _items[index]!;
            }
            return result;
        }
    }

    /// <summary>Removes all packets. <see cref="DroppedCount"/> is preserved as a lifetime counter.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            Array.Clear(_items);
            _head = 0;
            _count = 0;
        }
    }
}
