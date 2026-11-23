using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.4.0 — SNMP closure, mapping side: ifXTable 64-bit counters merge into
/// <see cref="SnmpInterface"/> per-interface, the 32-bit fields stay untouched,
/// and rows that exist only in ifXTable still surface.
/// </summary>
public class SnmpIfXTableMappingTests
{
    private static Dictionary<string, string> Varbinds(params (string Oid, string Value)[] entries)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (oid, value) in entries) dict[oid] = value;
        return dict;
    }

    [Fact]
    public void MapInterfaces_MergesHighCapacityCountersPerInterface()
    {
        var varbinds = Varbinds(
            ("1.3.6.1.2.1.2.2.1.2.1", "eth0"),
            ("1.3.6.1.2.1.2.2.1.8.1", "1"),
            ("1.3.6.1.2.1.2.2.1.10.1", "705032704"),           // 5_000_000_000 mod 2^32
            ("1.3.6.1.2.1.2.2.1.16.1", "42"),
            ("1.3.6.1.2.1.31.1.1.1.6.1", "5000000000"),        // ifHCInOctets > 2^32
            ("1.3.6.1.2.1.31.1.1.1.10.1", "6000000001"));      // ifHCOutOctets > 2^32

        var row = Assert.Single(SnmpMapping.MapInterfaces(varbinds));

        Assert.Equal(1, row.Index);
        Assert.Equal("eth0", row.Name);
        Assert.Equal(705_032_704UL, row.InOctets);
        Assert.Equal(42UL, row.OutOctets);
        Assert.Equal(5_000_000_000UL, row.InOctets64);
        Assert.Equal(6_000_000_001UL, row.OutOctets64);
        Assert.True(row.HasHighCapacityCounters);
        Assert.Equal(5_000_000_000UL, row.EffectiveInOctets);
        Assert.Equal(6_000_000_001UL, row.EffectiveOutOctets);
    }

    [Fact]
    public void MapInterfaces_HighCapacityPresenceIsPerInterface()
    {
        // The agent serves ifXTable for index 1 only; index 2 must stay 32-bit-only.
        var varbinds = Varbinds(
            ("1.3.6.1.2.1.2.2.1.2.1", "eth0"),
            ("1.3.6.1.2.1.2.2.1.10.1", "100"),
            ("1.3.6.1.2.1.31.1.1.1.6.1", "9000000000"),
            ("1.3.6.1.2.1.2.2.1.2.2", "wlan0"),
            ("1.3.6.1.2.1.2.2.1.10.2", "200"),
            ("1.3.6.1.2.1.2.2.1.16.2", "300"));

        var interfaces = SnmpMapping.MapInterfaces(varbinds);

        Assert.Equal(2, interfaces.Count);
        Assert.True(interfaces[0].HasHighCapacityCounters);
        Assert.Equal(9_000_000_000UL, interfaces[0].InOctets64);
        Assert.Null(interfaces[0].OutOctets64);
        Assert.False(interfaces[1].HasHighCapacityCounters);
        Assert.Null(interfaces[1].InOctets64);
        Assert.Null(interfaces[1].OutOctets64);
        Assert.Equal(200UL, interfaces[1].EffectiveInOctets);
        Assert.Equal(300UL, interfaces[1].EffectiveOutOctets);
    }

    [Fact]
    public void MapInterfaces_IfXTableOnlyRowStillAppears()
    {
        var varbinds = Varbinds(("1.3.6.1.2.1.31.1.1.1.6.7", "123456789012"));

        var row = Assert.Single(SnmpMapping.MapInterfaces(varbinds));

        Assert.Equal(new SnmpInterface(7, "if7", "unknown", 0UL, 0UL, 123_456_789_012UL, null), row);
        Assert.True(row.HasHighCapacityCounters);
    }

    [Fact]
    public void MapInterfaces_WithoutIfXTable_KeepsLegacyShape()
    {
        // Positional construction/comparison with the pre-v2.4.0 5-argument
        // shape must keep working: the HC fields default to null.
        var varbinds = Varbinds(
            ("1.3.6.1.2.1.2.2.1.2.1", "eth0"),
            ("1.3.6.1.2.1.2.2.1.10.1", "10"),
            ("1.3.6.1.2.1.2.2.1.16.1", "20"));

        var row = Assert.Single(SnmpMapping.MapInterfaces(varbinds));

        Assert.Equal(new SnmpInterface(1, "eth0", "unknown", 10UL, 20UL), row);
        Assert.False(row.HasHighCapacityCounters);
    }
}

/// <summary>v2.4.0 — wrap-safe counter arithmetic (pure).</summary>
public class SnmpCounterMathTests
{
    [Fact]
    public void CounterDelta_NormalIncrement()
    {
        Assert.Equal(300UL, SnmpCounterMath.CounterDelta(1_000, 1_300, 32));
        Assert.Equal(300UL, SnmpCounterMath.CounterDelta(1_000, 1_300, 64));
        Assert.Equal(0UL, SnmpCounterMath.CounterDelta(7, 7, 32));
    }

    [Fact]
    public void CounterDelta_32BitWrapsAcross2To32()
    {
        // 4_294_967_000 → wrap → 500 is an increment of 796 octets.
        Assert.Equal(796UL, SnmpCounterMath.CounterDelta(4_294_967_000UL, 500UL, 32));
    }

    [Fact]
    public void CounterDelta_64BitWrapsAcross2To64()
    {
        Assert.Equal(15UL, SnmpCounterMath.CounterDelta(ulong.MaxValue - 9, 5UL, 64));
    }

    [Fact]
    public void CounterDelta_RejectsOtherWidths() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => SnmpCounterMath.CounterDelta(0, 1, 16));

    [Fact]
    public void BitsPerSecond_NormalRate()
    {
        // 125_000 octets in 1 s = 1 Mbit/s.
        Assert.Equal(1_000_000.0, SnmpCounterMath.BitsPerSecond(0, 125_000, 32, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void BitsPerSecond_32BitWrapRate()
    {
        // The spec example: prev 4_294_967_000 → curr 500 over 10 s = 796 octets → 636.8 bit/s.
        var bps = SnmpCounterMath.BitsPerSecond(4_294_967_000UL, 500UL, 32, TimeSpan.FromSeconds(10));
        Assert.NotNull(bps);
        Assert.Equal(636.8, bps.Value, precision: 6);
    }

    [Fact]
    public void BitsPerSecond_64BitResetIsNullViaCap()
    {
        // Counter reset (5e9 → 100) read as a 64-bit wrap implies ~1.5e19 bit/s.
        Assert.Null(SnmpCounterMath.BitsPerSecond(5_000_000_000UL, 100UL, 64, TimeSpan.FromSeconds(10)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void BitsPerSecond_NonPositiveElapsedIsNull(double seconds) =>
        Assert.Null(SnmpCounterMath.BitsPerSecond(0, 1_000, 32, TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void BitsPerSecond_CustomCapIsHonoured()
    {
        // 1_000_000 octets in 1 s = 8 Mbit/s: fine under the default cap, null under 1 Mbit/s.
        Assert.NotNull(SnmpCounterMath.BitsPerSecond(0, 1_000_000, 64, TimeSpan.FromSeconds(1)));
        Assert.Null(SnmpCounterMath.BitsPerSecond(0, 1_000_000, 64, TimeSpan.FromSeconds(1),
            maxPlausibleBitsPerSecond: 1_000_000));
    }
}

/// <summary>v2.4.0 — stateful rate tracker: baselines, resets, width preference.</summary>
public class SnmpRateTrackerTests
{
    private static SnmpInterface Iface(ulong inOctets, ulong outOctets, ulong? in64 = null, ulong? out64 = null, int index = 1) =>
        new(index, "eth0", "up", inOctets, outOctets, in64, out64);

    private static Func<DateTimeOffset> FakeClock(List<DateTimeOffset> state) => () => state[0];

    [Fact]
    public void Observe_FirstSampleIsNullThenRatesFlow()
    {
        var now = new List<DateTimeOffset> { DateTimeOffset.UnixEpoch };
        var tracker = new SnmpRateTracker(FakeClock(now));

        Assert.Null(tracker.Observe("dev", Iface(1_000, 2_000), null));
        now[0] = now[0].AddSeconds(10);
        var rate = tracker.Observe("dev", Iface(2_000, 4_000), null);

        Assert.NotNull(rate);
        Assert.Equal(800.0, rate.Value.InBps);    // 1_000 octets / 10 s
        Assert.Equal(1_600.0, rate.Value.OutBps); // 2_000 octets / 10 s
    }

    [Fact]
    public void Observe_UsesUptimeDeltaWhenSupplied()
    {
        var tracker = new SnmpRateTracker();
        Assert.Null(tracker.Observe("dev", Iface(0, 0), TimeSpan.FromSeconds(100)));
        // Wall clock barely moved, but sysUpTime advanced 10 s: the rate must
        // be computed from the uptime delta.
        var rate = tracker.Observe("dev", Iface(1_250, 0), TimeSpan.FromSeconds(110));
        Assert.NotNull(rate);
        Assert.Equal(1_000.0, rate.Value.InBps);
    }

    [Fact]
    public void Observe_UptimeGoingBackwardsIsAReset()
    {
        var tracker = new SnmpRateTracker();
        Assert.Null(tracker.Observe("dev", Iface(5_000, 5_000), TimeSpan.FromSeconds(500)));
        // Reboot: uptime restarts near zero and counters restart with it.
        Assert.Null(tracker.Observe("dev", Iface(100, 100), TimeSpan.FromSeconds(3)));
        // The post-reset snapshot is the new baseline, so rates flow again.
        var rate = tracker.Observe("dev", Iface(1_100, 100), TimeSpan.FromSeconds(13));
        Assert.NotNull(rate);
        Assert.Equal(800.0, rate.Value.InBps);
    }

    [Fact]
    public void Observe_Prefers64BitCountersWhenBothPresent()
    {
        var now = new List<DateTimeOffset> { DateTimeOffset.UnixEpoch };
        var tracker = new SnmpRateTracker(FakeClock(now));
        // 32-bit fields deliberately disagree with the 64-bit ones; the rate
        // must come from the 64-bit pair (2_500 octets in 10 s = 2_000 bit/s).
        Assert.Null(tracker.Observe("dev", Iface(111, 0, in64: 5_000_000_000UL, out64: 0UL), null));
        now[0] = now[0].AddSeconds(10);
        var rate = tracker.Observe("dev", Iface(999_999, 0, in64: 5_000_002_500UL, out64: 0UL), null);
        Assert.NotNull(rate);
        Assert.Equal(2_000.0, rate.Value.InBps);
    }

    [Fact]
    public void Observe_32BitWrapProducesRateNotReset()
    {
        var now = new List<DateTimeOffset> { DateTimeOffset.UnixEpoch };
        var tracker = new SnmpRateTracker(FakeClock(now));
        Assert.Null(tracker.Observe("dev", Iface(4_294_967_000UL, 0), null));
        now[0] = now[0].AddSeconds(10);
        var rate = tracker.Observe("dev", Iface(500, 0), null);
        Assert.NotNull(rate);
        Assert.Equal(636.8, rate.Value.InBps, precision: 6);
    }

    [Fact]
    public void Observe_64BitResetIsNullAndRebaselines()
    {
        var now = new List<DateTimeOffset> { DateTimeOffset.UnixEpoch };
        var tracker = new SnmpRateTracker(FakeClock(now));
        Assert.Null(tracker.Observe("dev", Iface(0, 0, in64: 5_000_000_000UL, out64: 0UL), null));
        now[0] = now[0].AddSeconds(10);
        Assert.Null(tracker.Observe("dev", Iface(0, 0, in64: 100UL, out64: 0UL), null));
        now[0] = now[0].AddSeconds(10);
        var rate = tracker.Observe("dev", Iface(0, 0, in64: 1_100UL, out64: 0UL), null);
        Assert.NotNull(rate);
        Assert.Equal(800.0, rate.Value.InBps);
    }

    [Fact]
    public void Observe_WidthChangeIsNull()
    {
        var now = new List<DateTimeOffset> { DateTimeOffset.UnixEpoch };
        var tracker = new SnmpRateTracker(FakeClock(now));
        Assert.Null(tracker.Observe("dev", Iface(1_000, 0), null));
        now[0] = now[0].AddSeconds(10);
        // ifXTable appeared between polls: incomparable widths → null once.
        Assert.Null(tracker.Observe("dev", Iface(1_000, 0, in64: 5_000_000_000UL, out64: 0UL), null));
    }

    [Fact]
    public void Observe_DevicesAndInterfacesAreIndependent()
    {
        var now = new List<DateTimeOffset> { DateTimeOffset.UnixEpoch };
        var tracker = new SnmpRateTracker(FakeClock(now));
        Assert.Null(tracker.Observe("a", Iface(0, 0), null));
        Assert.Null(tracker.Observe("b", Iface(0, 0), null));
        Assert.Null(tracker.Observe("a", Iface(0, 0, index: 2), null));
        Assert.Equal(3, tracker.TrackedCount);
        tracker.RemoveDevice("a");
        Assert.Equal(1, tracker.TrackedCount);
        tracker.Clear();
        Assert.Equal(0, tracker.TrackedCount);
    }

    [Fact]
    public async Task Observe_IsThreadSafeUnderParallelPolls()
    {
        var tracker = new SnmpRateTracker();
        var tasks = Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 200; i++)
                tracker.Observe($"dev{worker}", Iface((ulong)i * 10, 0), null);
        }));
        await Task.WhenAll(tasks);
        Assert.Equal(8, tracker.TrackedCount);
    }
}
