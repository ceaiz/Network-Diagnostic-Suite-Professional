using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>v2.8.0 (item 24): the real DNS leak check — resolver-egress
/// detection via the myaddr probe name. All tests use test doubles (no
/// network): the delegates stand in for the system path and for direct
/// queries to the configured servers, returning the egress A records the
/// authoritative server would have produced for each path.</summary>
public sealed class DnsEgressLeakCheckTests
{
    private static DnsAnswer Egress(string resolver, string? egressIp, bool ok = true)
        => new(DnsEgressLeakCheck.EgressProbeName, "A", resolver, ok, 10,
            egressIp is null ? [] : [egressIp], ok ? null : "fail", DateTimeOffset.UtcNow);

    [Fact]
    public void Consistent_when_system_egress_matches_a_configured_server_egress()
        => Assert.Equal(DnsLeakVerdict.Consistent,
            DnsEgressLeakCheck.Evaluate(Egress("System", "1.1.1.1"), [Egress("1.1.1.1", "1.1.1.1")]).Verdict);

    [Fact]
    public void Consistent_when_forwarder_egress_is_shared()
        // Configured server is a router forwarder: both paths egress from its
        // upstream — the same address — so this is the configured path, not a leak.
        => Assert.Equal(DnsLeakVerdict.Consistent,
            DnsEgressLeakCheck.Evaluate(Egress("System", "203.0.113.9"), [Egress("192.168.1.1", "203.0.113.9")]).Verdict);

    [Fact]
    public void Suspicious_when_system_egress_matches_no_configured_server()
    {
        var result = DnsEgressLeakCheck.Evaluate(Egress("System", "203.0.113.66"),
            [Egress("1.1.1.1", "1.1.1.1"), Egress("8.8.8.8", "8.8.8.8")]);
        Assert.Equal(DnsLeakVerdict.SuspiciousDifferentResolver, result.Verdict);
        Assert.Contains("203.0.113.66", result.Detail);
    }

    [Fact]
    public void Suspicious_when_configured_servers_do_not_answer_probe_but_system_does()
        => Assert.Equal(DnsLeakVerdict.SuspiciousDifferentResolver,
            DnsEgressLeakCheck.Evaluate(Egress("System", "203.0.113.66"), [Egress("1.1.1.1", null, ok: false)]).Verdict);

    [Fact]
    public void Inconclusive_when_probe_fails_on_system_path_or_no_configured()
    {
        Assert.Equal(DnsLeakVerdict.Inconclusive,
            DnsEgressLeakCheck.Evaluate(Egress("System", null, ok: false), [Egress("1.1.1.1", "1.1.1.1")]).Verdict);
        Assert.Equal(DnsLeakVerdict.Inconclusive,
            DnsEgressLeakCheck.Evaluate(Egress("System", "1.1.1.1"), []).Verdict);
    }

    [Fact]
    public void ExtractEgress_parses_plain_and_quoted_ips_and_skips_junk()
    {
        Assert.Equal("1.2.3.4", DnsEgressLeakCheck.ExtractEgress(Egress("System", "1.2.3.4"))?.ToString());
        var quoted = new DnsAnswer(DnsEgressLeakCheck.EgressProbeName, "TXT", "System", true, 10,
            ["\"5.6.7.8\""], null, DateTimeOffset.UtcNow);
        Assert.Equal("5.6.7.8", DnsEgressLeakCheck.ExtractEgress(quoted)?.ToString());
        var junk = new DnsAnswer(DnsEgressLeakCheck.EgressProbeName, "A", "System", true, 10,
            ["not-an-ip"], null, DateTimeOffset.UtcNow);
        Assert.Null(DnsEgressLeakCheck.ExtractEgress(junk));
    }

    [Fact]
    public async Task CheckAsync_uses_delegates_and_detects_bypass()
    {
        var result = await DnsEgressLeakCheck.CheckAsync(["9.9.9.9"],
            (server, _) => Task.FromResult(Egress(server, "9.9.9.9")),
            _ => Task.FromResult(Egress("System", "198.51.100.23")));
        Assert.Equal(DnsLeakVerdict.SuspiciousDifferentResolver, result.Verdict);
    }

    [Fact]
    public async Task CheckAsync_exceptions_become_inconclusive()
    {
        var result = await DnsEgressLeakCheck.CheckAsync(["9.9.9.9"],
            (_, _) => throw new InvalidOperationException("boom"),
            _ => throw new InvalidOperationException("boom"));
        Assert.Equal(DnsLeakVerdict.Inconclusive, result.Verdict);
    }
}
