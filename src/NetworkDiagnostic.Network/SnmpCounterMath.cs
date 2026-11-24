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
    /// ~1.1 Gbit/s — which is why a caller tracking rates across polls should
    /// also watch sysUpTime going backwards when it is available.)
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
