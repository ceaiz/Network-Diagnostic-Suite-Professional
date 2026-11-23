using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Network;

public enum DnsLeakVerdict
{
    Consistent,
    SuspiciousDifferentResolver,
    Inconclusive
}

public sealed record DnsLeakResult(DnsLeakVerdict Verdict, string Detail);

/// <summary>DNS resolver consistency check (v2.2.0) — the locally-determinable
/// form of a "leak test": it compares what the OS system-resolver path returns
/// for a probe name with what the configured adapter DNS servers return when
/// queried directly. It cannot identify which resolver actually egressed
/// (no authoritative test server is operated), so divergence is reported as
/// suspicious, never as proof.</summary>
public sealed class DnsLeakCheck
{
    public static async Task<DnsLeakResult> CheckAsync(
        string probeName,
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
                catch (Exception ex) { configured.Add(new DnsAnswer(probeName, "A", server, false, 0, [], ex.Message, DateTimeOffset.UtcNow)); }
            }
            return Evaluate(system, configured);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return new DnsLeakResult(DnsLeakVerdict.Inconclusive, $"DNS check could not complete: {ex.GetType().Name}.");
        }
    }

    /// <summary>Pure verdict logic over already-fetched answers.</summary>
    public static DnsLeakResult Evaluate(DnsAnswer system, IReadOnlyList<DnsAnswer> configuredAnswers)
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(configuredAnswers);
        if (configuredAnswers.Count == 0)
            return new DnsLeakResult(DnsLeakVerdict.Inconclusive, "No configured DNS servers to compare against.");
        if (!system.Success || system.Answers.Count == 0)
            return new DnsLeakResult(DnsLeakVerdict.Inconclusive, "The system resolver path did not return answers, so no comparison is possible.");
        var anyConfiguredSuccess = configuredAnswers.Any(a => a.Success && a.Answers.Count > 0);
        if (!anyConfiguredSuccess)
            return new DnsLeakResult(DnsLeakVerdict.SuspiciousDifferentResolver,
                "The system path resolves the probe name, but no configured DNS server answered directly — queries appear to be handled by something other than the configured servers.");
        var systemSet = new HashSet<string>(system.Answers, StringComparer.OrdinalIgnoreCase);
        foreach (var a in configuredAnswers.Where(a => a.Success))
        {
            if (a.Answers.Any(x => systemSet.Contains(x)))
                return new DnsLeakResult(DnsLeakVerdict.Consistent,
                    $"System-path answers match the answers from configured server {a.Resolver}.");
        }
        return new DnsLeakResult(DnsLeakVerdict.SuspiciousDifferentResolver,
            "System-path answers differ from every configured server's answers (anycast/CDN variance is possible, but the system path does not appear to use the configured servers).");
    }
}
