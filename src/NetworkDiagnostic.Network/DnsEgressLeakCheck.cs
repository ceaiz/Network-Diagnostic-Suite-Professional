using System.Net;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Network;

/// <summary>
/// Real DNS leak check (v2.8.0, item 24) — resolver-egress detection, the
/// technique public leak tests (dnsleaktest.com et al.) use, adapted to what
/// this app can do with its own DNS client and NO operated test server:
///
/// An A query for <see cref="EgressProbeName"/> (Google Public DNS's
/// resolver-identification name, o-o.myaddr.l.google.com) is answered by
/// Google's authoritative servers with an A record whose value is the IP
/// address the query EGRESSED from — i.e. the recursive resolver that
/// actually asked Google, not the resolver the client addressed. Asking
/// twice exposes a bypass:
///   • through the OS system-resolver path → the egress resolver the system
///     path really uses;
///   • directly of each configured adapter DNS server → that server's egress.
/// If the system path's egress is none of the configured servers' egresses,
/// system queries are being resolved by something else (a router/DHCP-pushed
/// resolver overriding the adapter settings, an OS-level encrypted-DNS
/// profile, ISP interception) — a genuine leak signal, not the
/// answer-content comparison the older <see cref="DnsLeakCheck"/> performs
/// (kept: it needs no third-party probe name and works fully offline).
///
/// Honest limits: (1) the probe depends on a third-party authoritative
/// service; when it does not answer, the verdict is Inconclusive, never a
/// guess. (2) It sees the OS resolver path only — per-app encrypted DNS
/// (e.g. a browser's built-in DoH) bypasses the OS path by design and is
/// out of scope. (3) A configured server that is itself a forwarder (home
/// router) legitimately egresses from its upstream; system and direct
/// queries through it share that egress, so they still compare Consistent.
/// (4) The probe name's answer may be cached briefly by the resolver; the
/// egress identity does not change between cache hits, so caching does not
/// distort the verdict.
/// </summary>
public static class DnsEgressLeakCheck
{
    /// <summary>Resolver-identification name: its A record is the querying resolver's egress IP.</summary>
    public const string EgressProbeName = "o-o.myaddr.l.google.com";

    /// <summary>Extracts the egress resolver IP from an egress-probe answer:
    /// the first answer that parses as an IP address, or null.</summary>
    public static IPAddress? ExtractEgress(DnsAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        if (!answer.Success) return null;
        foreach (var candidate in answer.Answers)
        {
            // TXT-style answers may arrive quoted; A answers are bare IPs.
            var text = candidate.Trim().Trim('"');
            if (IPAddress.TryParse(text, out var ip)) return ip;
        }
        return null;
    }

    /// <summary>Pure verdict logic over already-fetched egress-probe answers.</summary>
    public static DnsLeakResult Evaluate(DnsAnswer system, IReadOnlyList<DnsAnswer> configuredAnswers)
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(configuredAnswers);
        if (configuredAnswers.Count == 0)
            return new DnsLeakResult(DnsLeakVerdict.Inconclusive, "No configured DNS servers to compare against.");
        var systemEgress = ExtractEgress(system);
        if (systemEgress is null)
            return new DnsLeakResult(DnsLeakVerdict.Inconclusive,
                "The egress probe did not return a resolver address through the system path, so no egress comparison is possible.");
        var configuredEgresses = configuredAnswers
            .Select(a => (Answer: a, Egress: ExtractEgress(a)))
            .Where(x => x.Egress is not null)
            .ToList();
        if (configuredEgresses.Count == 0)
            return new DnsLeakResult(DnsLeakVerdict.SuspiciousDifferentResolver,
                $"System-path queries egress via {systemEgress}, but no configured DNS server answered the egress probe directly — queries appear to be handled by something other than the configured servers.");
        foreach (var (answer, egress) in configuredEgresses)
        {
            if (systemEgress.Equals(egress))
                return new DnsLeakResult(DnsLeakVerdict.Consistent,
                    $"System-path queries egress via {systemEgress}, matching configured server {answer.Resolver} (egress {egress}).");
        }
        var configuredList = string.Join(", ", configuredEgresses.Select(x => $"{x.Answer.Resolver}→{x.Egress}"));
        return new DnsLeakResult(DnsLeakVerdict.SuspiciousDifferentResolver,
            $"System-path queries egress via {systemEgress}, which matches none of the configured servers' egresses ({configuredList}) — DNS is bypassing the configured path.");
    }

    /// <summary>
    /// Runs the egress probe: <paramref name="querySystem"/> queries
    /// <see cref="EgressProbeName"/> through the OS system-resolver path and
    /// <paramref name="queryServerDirectly"/> queries it directly of one
    /// configured server. Delegates keep this testable without a network.
    /// </summary>
    public static async Task<DnsLeakResult> CheckAsync(
        IReadOnlyList<string> configuredServers,
        Func<string, CancellationToken, Task<DnsAnswer>> queryServerDirectly,
        Func<CancellationToken, Task<DnsAnswer>> querySystem,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(configuredServers);
        ArgumentNullException.ThrowIfNull(queryServerDirectly);
        ArgumentNullException.ThrowIfNull(querySystem);
        try
        {
            if (configuredServers.Count == 0)
                return new DnsLeakResult(DnsLeakVerdict.Inconclusive, "No configured adapter DNS servers were supplied.");
            var system = await querySystem(ct);
            var configured = new List<DnsAnswer>();
            foreach (var server in configuredServers.Where(s => !string.IsNullOrWhiteSpace(s)))
            {
                try { configured.Add(await queryServerDirectly(server, ct)); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { configured.Add(new DnsAnswer(EgressProbeName, "A", server, false, 0, [], ex.Message, DateTimeOffset.UtcNow)); }
            }
            return Evaluate(system, configured);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return new DnsLeakResult(DnsLeakVerdict.Inconclusive, $"DNS egress check could not complete: {ex.GetType().Name}.");
        }
    }
}
