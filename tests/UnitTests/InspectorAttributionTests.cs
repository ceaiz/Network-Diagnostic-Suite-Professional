using System.Net;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.7.0 Phase 0.4: attribution coverage. Synthetic owner tables drive
/// ProcessAttributionService through its test seams (injected clock and
/// process-identity/name providers), covering the cases that made real
/// applications' traffic invisible or mislabelled: connections that vanish
/// between polls, UDP and wildcard listeners, IPv4/IPv6, PID 0/4, processes
/// that exited before the poll, PID reuse, and missing packet metadata.
/// Every packet must come back with an honest classification — Attributed,
/// System, Unknown or Unavailable — never a wrong process.
/// </summary>
public sealed class InspectorAttributionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeClock
    {
        public DateTimeOffset Now = T0;
        public DateTimeOffset Read() => Now;
    }

    private static DecodedPacket Packet(
        bool outbound = true,
        TrafficProtocol protocol = TrafficProtocol.Https,
        string local = "192.168.1.10", int localPort = 51000,
        string remote = "8.8.8.8", int remotePort = 443)
    {
        var src = outbound ? local : remote;
        var dst = outbound ? remote : local;
        var sport = outbound ? localPort : remotePort;
        var dport = outbound ? remotePort : localPort;
        return new DecodedPacket(T0, src, dst, sport, dport, protocol, 100, outbound, [],
            IPAddress.Parse(src), IPAddress.Parse(dst));
    }

    private static ConnectionRow Tcp(int pid, string local = "192.168.1.10", int lport = 51000, string remote = "8.8.8.8", int rport = 443) =>
        new(true, IPAddress.Parse(local), lport, IPAddress.Parse(remote), rport, pid);

    private static ConnectionRow Udp(int pid, string local = "192.168.1.10", int lport = 51000) =>
        new(false, IPAddress.Parse(local), lport, IPAddress.Any, 0, pid);

    private static ProcessAttributionService Service(
        FakeClock clock, Func<int, string?>? names = null, Func<int, DateTimeOffset?>? startTimes = null) =>
        new(ownerCacheTtl: TimeSpan.FromSeconds(30), clock: clock.Read,
            processStartTimeProvider: startTimes ?? (_ => null),
            processNameResolver: names ?? (_ => null));

    [Fact]
    public void ShortLivedTcp_VanishesBetweenPolls_StillAttributedWithinTtl_ThenUnknown()
    {
        var clock = new FakeClock();
        var svc = Service(clock, names: pid => pid == 4242 ? "shortlived" : null);
        svc.SetSnapshot(new ConnectionTableSnapshot([Tcp(4242)]));
        // Next poll: the connection is already gone from the live table.
        svc.SetSnapshot(ConnectionTableSnapshot.Empty);

        var result = svc.ResolveAttribution(Packet());
        Assert.Equal(AttributionKind.Attributed, result.Kind);
        Assert.Equal(4242, result.ProcessId);
        Assert.Equal("shortlived", result.DisplayName);

        // After the TTL the memory expires and classification is honest.
        clock.Now = T0.AddSeconds(31);
        var expired = svc.ResolveAttribution(Packet());
        Assert.Equal(AttributionKind.Unknown, expired.Kind);
        Assert.Equal("Unknown", expired.DisplayName);
    }

    [Fact]
    public void UdpConnection_VanishesBetweenPolls_StillAttributedWithinTtl()
    {
        var clock = new FakeClock();
        var svc = Service(clock, names: _ => "dnsapp");
        svc.SetSnapshot(new ConnectionTableSnapshot([Udp(777)]));
        svc.SetSnapshot(ConnectionTableSnapshot.Empty);
        var result = svc.ResolveAttribution(Packet(protocol: TrafficProtocol.Udp));
        Assert.Equal(AttributionKind.Attributed, result.Kind);
        Assert.Equal(777, result.ProcessId);
        Assert.Equal("dnsapp", result.DisplayName);
    }

    [Fact]
    public void IPv6TcpRow_Attributes_IPv4AndIPv6BothCovered()
    {
        var clock = new FakeClock();
        var svc = Service(clock, names: _ => "v6app");
        var row = new ConnectionRow(true, IPAddress.Parse("2001:db8::10"), 51000, IPAddress.Parse("2001:db8::1"), 443, 888);
        svc.SetSnapshot(new ConnectionTableSnapshot([row, Tcp(999)]));
        var v6 = svc.ResolveAttribution(Packet(local: "2001:db8::10", remote: "2001:db8::1"));
        Assert.Equal(AttributionKind.Attributed, v6.Kind);
        Assert.Equal(888, v6.ProcessId);
        var v4 = svc.ResolveAttribution(Packet());
        Assert.Equal(999, v4.ProcessId);
    }

    [Fact]
    public void PidZero_AndPidFour_ClassifyAsSystem()
    {
        var clock = new FakeClock();
        var svc = Service(clock);
        svc.SetSnapshot(new ConnectionTableSnapshot([Tcp(0), Tcp(4, lport: 52000)]));
        var idle = svc.ResolveAttribution(Packet());
        Assert.Equal(AttributionKind.System, idle.Kind);
        Assert.Equal("System", idle.DisplayName);
        Assert.True(svc.TryGetProcess(Packet(), out var pid, out var name));
        Assert.Equal(0, pid);
        Assert.Equal("System", name);
        var system = svc.ResolveAttribution(Packet(localPort: 52000));
        Assert.Equal(AttributionKind.System, system.Kind);
        Assert.Equal(4, system.ProcessId);
    }

    [Fact]
    public void ProcessExitedBeforePoll_AttributedByPidWithFallbackLabel()
    {
        // The row exists but the process is gone: the name resolver finds
        // nothing (real GetProcessById would throw). The packet must stay
        // visible, attributed to its PID — not dropped, not mislabelled.
        var clock = new FakeClock();
        var svc = Service(clock, names: _ => null);
        svc.SetSnapshot(new ConnectionTableSnapshot([Tcp(31337)]));
        var result = svc.ResolveAttribution(Packet());
        Assert.Equal(AttributionKind.Attributed, result.Kind);
        Assert.Equal(31337, result.ProcessId);
        Assert.Null(result.ProcessName);
        Assert.Equal("PID 31337", result.DisplayName);
    }

    [Fact]
    public void PidReuse_CachedNameOfDeadProcess_IsNotInherited()
    {
        var clock = new FakeClock();
        var start1 = T0.AddHours(-2);
        var start2 = T0.AddMinutes(-1);
        var currentStart = start1;
        string? currentName = "oldproc";
        var svc = Service(clock, names: _ => currentName, startTimes: _ => currentStart);
        var rows = new ConnectionTableSnapshot([Tcp(777)]);
        svc.SetSnapshot(rows);
        Assert.Equal("oldproc", svc.ResolveAttribution(Packet()).ProcessName);

        // The process exits, the OS reuses PID 777 for a different process,
        // and the next poll still lists PID 777 — with a new start time.
        currentStart = start2;
        currentName = "newproc";
        svc.SetSnapshot(rows);
        var result = svc.ResolveAttribution(Packet());
        Assert.Equal(AttributionKind.Attributed, result.Kind);
        Assert.Equal("newproc", result.ProcessName);
    }

    [Fact]
    public void ExitedProcess_KeepsLastKnownName_ForOwnerCacheHits()
    {
        // Name resolved while the process lived; after it exits, owner-cache
        // hits still show its real name instead of degrading to "PID n".
        var clock = new FakeClock();
        var alive = true;
        var svc = Service(clock, names: _ => alive ? "goneproc" : null);
        svc.SetSnapshot(new ConnectionTableSnapshot([Tcp(888)]));
        Assert.Equal("goneproc", svc.ResolveAttribution(Packet()).ProcessName);
        alive = false;
        svc.SetSnapshot(ConnectionTableSnapshot.Empty);
        var result = svc.ResolveAttribution(Packet());
        Assert.Equal(AttributionKind.Attributed, result.Kind);
        Assert.Equal("goneproc", result.ProcessName);
    }

    [Fact]
    public void MissingMetadata_PacketWithoutEndpoints_ClassifiesUnknown_NotCrash()
    {
        var clock = new FakeClock();
        var svc = Service(clock);
        svc.SetSnapshot(new ConnectionTableSnapshot([Tcp(111)]));
        var bare = new DecodedPacket(T0, "AA-BB-CC-DD-EE-FF", "11-22-33-44-55-66", null, null,
            TrafficProtocol.Arp, 60, false, [], null, null);
        var result = svc.ResolveAttribution(bare);
        Assert.Equal(AttributionKind.Unknown, result.Kind);
        Assert.Equal("Unknown", result.DisplayName);
        Assert.False(svc.TryGetProcess(bare, out _, out _));
    }

    [Fact]
    public void Unavailable_WhenAttributionNeverStarted_ThenUnknownOnceSnapshotExists()
    {
        var clock = new FakeClock();
        var svc = Service(clock);
        Assert.False(svc.IsAvailable);
        var unavailable = svc.ResolveAttribution(Packet());
        Assert.Equal(AttributionKind.Unavailable, unavailable.Kind);
        Assert.Equal("Unavailable", unavailable.DisplayName);

        svc.SetSnapshot(ConnectionTableSnapshot.Empty);
        Assert.True(svc.IsAvailable);
        Assert.Equal(AttributionKind.Unknown, svc.ResolveAttribution(Packet()).Kind);
    }

    [Fact]
    public void WildcardUdpListener_MatchesConcreteLocalAddress_SameFamilyOnly()
    {
        var wildcard = new ConnectionRow(false, IPAddress.Any, 53, IPAddress.Any, 0, 555);
        var table = new ConnectionTableSnapshot([wildcard]);
        Assert.Equal(555, ProcessAttributionMatcher.Match(Packet(protocol: TrafficProtocol.Udp, localPort: 53), table));

        var wildcard6 = new ConnectionRow(false, IPAddress.IPv6Any, 53, IPAddress.IPv6Any, 0, 556);
        var table6 = new ConnectionTableSnapshot([wildcard6]);
        var v6Packet = Packet(protocol: TrafficProtocol.Udp, local: "fe80::1", localPort: 53, remote: "2001:db8::1", remotePort: 53);
        Assert.Equal(556, ProcessAttributionMatcher.Match(v6Packet, table6));
        // The IPv4 wildcard must not claim an IPv6 endpoint.
        Assert.Null(ProcessAttributionMatcher.Match(v6Packet, table));
    }

    [Fact]
    public void LiveSnapshot_WinsOverOwnerCache()
    {
        var clock = new FakeClock();
        var svc = Service(clock, names: pid => pid == 100 ? "first" : "second");
        svc.SetSnapshot(new ConnectionTableSnapshot([Tcp(100)]));
        // A different process now owns the endpoint in the live table; the
        // cache still remembers PID 100 but must not shadow the live row.
        svc.SetSnapshot(new ConnectionTableSnapshot([Tcp(200)]));
        var result = svc.ResolveAttribution(Packet());
        Assert.Equal(200, result.ProcessId);
        Assert.Equal("second", result.ProcessName);
    }

    [Fact]
    public void OwnerCache_TtlIsClampedAndExposed()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), new LastKnownOwnerCache(TimeSpan.FromMilliseconds(1)).Ttl);
        Assert.Equal(TimeSpan.FromMinutes(10), new LastKnownOwnerCache(TimeSpan.FromHours(1)).Ttl);
        Assert.Equal(TimeSpan.FromSeconds(30), new LastKnownOwnerCache().Ttl);
    }
}
