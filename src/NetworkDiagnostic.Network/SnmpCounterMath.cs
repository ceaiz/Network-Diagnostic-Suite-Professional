namespace NetworkDiagnostic.Network;

/// <summary>
/// Wrap-safe arithmetic for SNMP octet counters (v2.4.0). Counters are modular:
/// a 32-bit Counter32 wraps at 2^32 and a Counter64 at 2^64, so the delta between
/// two samples is always computed modulo the counter width — a wrap then reads
/// as the small true increment instead of a huge negative jump. Pure functions,
/// unit-tested without a network.
/// </summary>
public static class SnmpCounterMath
{
    /// <summary>Default plausibility cap for <see cref="BitsPerSecond"/>:
    /// 400 Gbit/s — above every interface speed this app will plausibly poll
    /// (400 GbE included), so a computed rate above it means the counter did not
    /// advance normally (see <see cref="BitsPerSecond"/>).</summary>
    public const double DefaultMaxPlausibleBitsPerSecond = 400_000_000_000.0;

    /// <summary>
    /// Modular delta between two counter samples of width <paramref name="counterBits"/>
    /// (32 or 64). For 64-bit counters this is plain unchecked subtraction (the
    /// modulus is the native <see cref="ulong"/> range); for 32-bit counters the
    /// subtraction is performed in <see cref="uint"/> arithmetic so a wrap across
    /// 2^32 yields the true increment. Only the low <paramref name="counterBits"/>
    /// bits of each sample participate.
    /// </summary>
    public static ulong CounterDelta(ulong previous, ulong current, int counterBits) => counterBits switch
    {
        64 => unchecked(current - previous),
        32 => unchecked((uint)current - (uint)previous),
        _ => throw new ArgumentOutOfRangeException(nameof(counterBits), counterBits,
            "SNMP counters are 32-bit (Counter32) or 64-bit (Counter64)."),
    };

    /// <summary>
    /// Bits-per-second rate between two octet-counter samples, or null when no
    /// trustworthy rate exists: the elapsed time is zero/negative, or the implied
    /// rate exceeds <paramref name="maxPlausibleBitsPerSecond"/>.
    /// The cap exists because a counter <em>reset</em> (device reboot, agent
    /// restart, counter re-initialisation) is indistinguishable from a wrap at
    /// the modular-arithmetic level: a reset 64-bit counter produces a delta near
    /// 2^64, i.e. an astronomically impossible rate, and the cap is what unmasks
    /// it. (For 32-bit counters a reset can still slip under the cap at long poll
    /// intervals — the maximum fake rate from a 2^32 wrap over 30 s is only
    /// ~1.1 Gbit/s — which is why <see cref="SnmpRateTracker"/> also watches
    /// sysUpTime going backwards when the caller supplies it.)
    /// </summary>
    public static double? BitsPerSecond(ulong previous, ulong current, int counterBits, TimeSpan elapsed,
        double maxPlausibleBitsPerSecond = DefaultMaxPlausibleBitsPerSecond)
    {
        if (maxPlausibleBitsPerSecond <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxPlausibleBitsPerSecond), maxPlausibleBitsPerSecond,
                "The plausibility cap must be positive.");
        if (elapsed <= TimeSpan.Zero) return null;
        var deltaOctets = CounterDelta(previous, current, counterBits);
        var bitsPerSecond = deltaOctets * 8.0 / elapsed.TotalSeconds;
        return bitsPerSecond <= maxPlausibleBitsPerSecond ? bitsPerSecond : null;
    }
}

/// <summary>
/// Stateful per-(device, interface) rate tracker (v2.4.0). Feed it successive
/// <see cref="SnmpInterface"/> snapshots from <see cref="SnmpMonitorService"/>
/// polls; it returns the (InBps, OutBps) rate since the previous snapshot, or
/// null when no trustworthy rate exists: first sight of the interface, a
/// counter-width change (32-bit ↔ 64-bit), a sysUpTime regression (device
/// reboot), or an implausible delta (counter reset) per
/// <see cref="SnmpCounterMath.BitsPerSecond"/>. On every null the new snapshot
/// becomes the baseline, so the next poll can produce a rate again.
/// High-capacity (64-bit) counters are used whenever the current snapshot has
/// them, per direction; otherwise the 32-bit counters are used with wrap
/// handling. Elapsed time comes from the sysUpTime delta when both snapshots
/// supplied one, else from the (injectable) wall clock. Thread-safe.
/// </summary>
public sealed class SnmpRateTracker
{
    private sealed class Sample
    {
        public required ulong InOctets { get; init; }
        public required ulong OutOctets { get; init; }
        public required int InBits { get; init; }
        public required int OutBits { get; init; }
        public required DateTimeOffset ObservedAt { get; init; }
        public required TimeSpan? Uptime { get; init; }
    }

    private readonly Dictionary<(string Device, int Index), Sample> _samples = [];
    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;

    /// <summary>Creates a tracker using the UTC wall clock.</summary>
    public SnmpRateTracker() : this(null) { }

    /// <summary>Creates a tracker with an injectable clock (tests).</summary>
    public SnmpRateTracker(Func<DateTimeOffset>? clock) => _clock = clock ?? (static () => DateTimeOffset.UtcNow);

    /// <summary>Number of (device, interface) baselines currently held.</summary>
    public int TrackedCount
    {
        get { lock (_gate) return _samples.Count; }
    }

    /// <summary>
    /// Observes one interface snapshot for <paramref name="deviceKey"/> (any
    /// stable per-device key, e.g. host or configured name). Returns the
    /// (InBps, OutBps) rates since the previous observation of the same
    /// interface, or null as described on the class. <paramref name="sysUptime"/>
    /// is the device's sysUpTime from the same poll, when available.
    /// </summary>
    public (double InBps, double OutBps)? Observe(string deviceKey, SnmpInterface current, TimeSpan? sysUptime)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);
        ArgumentNullException.ThrowIfNull(current);
        var (inValue, inBits) = PickCounter(current.InOctets64, current.InOctets);
        var (outValue, outBits) = PickCounter(current.OutOctets64, current.OutOctets);
        var sample = new Sample
        {
            InOctets = inValue,
            OutOctets = outValue,
            InBits = inBits,
            OutBits = outBits,
            ObservedAt = _clock(),
            Uptime = sysUptime,
        };
        lock (_gate)
        {
            var key = (deviceKey, current.Index);
            if (!_samples.TryGetValue(key, out var previous))
            {
                _samples[key] = sample;
                return null;
            }

            // A counter-width change means the two samples count differently
            // (e.g. ifXTable appeared between polls): no comparable delta.
            if (previous.InBits != inBits || previous.OutBits != outBits)
            {
                _samples[key] = sample;
                return null;
            }

            // sysUpTime going backwards is a reboot: every counter restarted.
            if (sysUptime is { } uptime && previous.Uptime is { } previousUptime && uptime < previousUptime)
            {
                _samples[key] = sample;
                return null;
            }

            var elapsed = sysUptime is { } up && previous.Uptime is { } prevUp
                ? up - prevUp
                : sample.ObservedAt - previous.ObservedAt;
            var inBps = SnmpCounterMath.BitsPerSecond(previous.InOctets, inValue, inBits, elapsed);
            var outBps = SnmpCounterMath.BitsPerSecond(previous.OutOctets, outValue, outBits, elapsed);
            _samples[key] = sample;
            return inBps is { } i && outBps is { } o ? (i, o) : null;
        }
    }

    /// <summary>Drops every baseline held for <paramref name="deviceKey"/>.</summary>
    public void RemoveDevice(string deviceKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);
        lock (_gate)
        {
            var keys = _samples.Keys.Where(k => string.Equals(k.Device, deviceKey, StringComparison.Ordinal)).ToList();
            foreach (var key in keys) _samples.Remove(key);
        }
    }

    /// <summary>Drops all baselines.</summary>
    public void Clear()
    {
        lock (_gate) _samples.Clear();
    }

    private static (ulong Value, int Bits) PickCounter(ulong? highCapacity, ulong fallback32) =>
        highCapacity is { } hc ? (hc, 64) : (fallback32, 32);
}
