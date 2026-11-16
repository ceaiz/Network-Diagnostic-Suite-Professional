using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Analytics;

/// <summary>
/// Evidence-based rule engine. Every finding separates measured evidence (facts) from a possible
/// cause (inference) and carries a confidence percentage that reflects the strength of the evidence.
/// </summary>
/// <summary>One downsampled latency bucket produced by a history trend source.</summary>
public sealed record LatencyTrendPoint(
    DateTimeOffset BucketStartUtc, double? AvgMs, double? MinMs, double? MaxMs, int SampleCount);

/// <summary>One uptime bucket produced by a history trend source: the percentage of
/// measurements in the bucket that were up (for ping history, received at least one reply).</summary>
public sealed record UptimeTrendPoint(
    DateTimeOffset BucketStartUtc, double UptimePercent, int SampleCount, int UpSamples);

/// <summary>
/// Optional history-trend dependency for <see cref="AnalyticsEngine"/>. Defined here because the
/// Analytics project deliberately does not reference Infrastructure (where the SQLite
/// implementation, <c>HistoryTrendRepository</c>, lives); the composition root adapts the
/// repository to this interface — its trend records have the same shape.
/// </summary>
public interface IHistoryTrendSource
{
    Task<IReadOnlyList<LatencyTrendPoint>> GetLatencyTrendAsync(string target, DateTimeOffset fromUtc, DateTimeOffset toUtc, int maxPoints);
    Task<IReadOnlyList<UptimeTrendPoint>> GetUptimeTrendAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, double bucketHours);
}

public sealed class AnalyticsEngine : IAnalyticsEngine
{
    private readonly IHistoryTrendSource? _historyTrend;

    /// <summary>Creates the engine. <paramref name="historyTrend"/> is optional: without it the
    /// trend methods return empty results and <see cref="Analyze"/> is unaffected.</summary>
    public AnalyticsEngine(IHistoryTrendSource? historyTrend = null) => _historyTrend = historyTrend;

    /// <summary>Downsampled latency trend for a target, delegated to the injected history
    /// trend source; empty when no source was injected.</summary>
    public Task<IReadOnlyList<LatencyTrendPoint>> LatencyTrend(
        string target, DateTimeOffset fromUtc, DateTimeOffset toUtc, int maxPoints = 200)
        => _historyTrend is null
            ? Task.FromResult<IReadOnlyList<LatencyTrendPoint>>([])
            : _historyTrend.GetLatencyTrendAsync(target, fromUtc, toUtc, maxPoints);

    /// <summary>Uptime trend in buckets of <paramref name="bucketHours"/> hours, delegated to
    /// the injected history trend source; empty when no source was injected.</summary>
    public Task<IReadOnlyList<UptimeTrendPoint>> UptimeTrend(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, double bucketHours = 1)
        => _historyTrend is null
            ? Task.FromResult<IReadOnlyList<UptimeTrendPoint>>([])
            : _historyTrend.GetUptimeTrendAsync(fromUtc, toUtc, bucketHours);

    public IReadOnlyList<Finding> Analyze(SessionAnalysisInput input)
    {
        var findings = new List<Finding>();
        AnalyzeConnectivity(input, findings);
        AnalyzePings(input, findings);
        AnalyzeDns(input, findings);
        AnalyzeHttp(input, findings);
        AnalyzeTraceroutes(input, findings);
        AnalyzeBandwidth(input, findings);
        AnalyzeCertificates(input, findings);
        AnalyzeMonitoringWindow(input, findings);
        if (findings.Count == 0)
            findings.Add(new Finding(EventSeverity.Healthy, "No issue crossed the configured analysis thresholds",
                "Available measurements are within expected ranges.",
                "No action indicated by current evidence.", 100,
                "Keep monitoring; intermittent issues are best captured while they happen."));
        return findings;
    }

    private static void AnalyzeConnectivity(SessionAnalysisInput input, List<Finding> findings)
    {
        var inventory = input.Inventory;
        if (inventory is null) return;
        if (inventory.Adapters.Count > 0 && inventory.Adapters.All(a => a.Status != "Up"))
            findings.Add(new Finding(EventSeverity.Critical, "No active network adapter is up",
                $"{inventory.Adapters.Count} adapter(s) reported, none in the 'Up' state.",
                "Adapter disabled, cable disconnected, Wi-Fi off, or driver issue.", 80,
                "Check Wi-Fi/Ethernet state, airplane mode, cables, and the adapter driver."));
        else if (inventory.Adapters.Any(a => a.Status == "Up") && string.IsNullOrEmpty(inventory.DefaultGateway))
            findings.Add(new Finding(EventSeverity.Warning, "No default gateway on active adapters",
                "Active adapters report no IPv4 gateway; routing table has no default route.",
                "DHCP problem, router down, or an intentional VPN/point-to-point topology.", 60,
                "Renew DHCP settings and verify the router; ignore if this network is intentionally gateway-less."));
        if (inventory.IPv4Internet == false)
            findings.Add(new Finding(EventSeverity.Critical, "IPv4 Internet reachability probe failed",
                "ICMP probe to 1.1.1.1 over IPv4 received no reply.",
                "Internet outage, provider problem, or ICMP filtering en route.", 55,
                "Compare gateway reachability and HTTP checks; ICMP failure alone does not prove the Internet is down."));
        if (inventory.IPv6Internet == false)
            findings.Add(new Finding(EventSeverity.Informational, "IPv6 Internet reachability probe failed",
                "ICMP probe to 2606:4700:4700::1111 over IPv6 received no reply.",
                "No IPv6 connectivity provisioned, or ICMPv6 filtering en route.", 50,
                "IPv6 absence is normal on many networks; verify only if IPv6 is expected to work here."));
    }

    private static void AnalyzePings(SessionAnalysisInput input, List<Finding> findings)
    {
        foreach (var ping in input.PingResults)
        {
            if (ping.Statistics.Sent == 0) continue;
            if (ping.Statistics.Received == 0)
                findings.Add(new Finding(EventSeverity.Critical, $"No ICMP replies from {ping.Target}",
                    $"{ping.Statistics.Sent} packet(s) sent, 0 received (100% loss).",
                    "Target offline, blocking ICMP, or unreachable on the current route.", 55,
                    "Test the gateway and a second known host, then try an HTTP check before concluding the target is down."));
            else if (ping.Statistics.PacketLossPercent >= 5)
                findings.Add(new Finding(EventSeverity.Warning, $"Packet loss to {ping.Target}",
                    $"Measured loss {ping.Statistics.PacketLossPercent:F1}% ({ping.Statistics.Received}/{ping.Statistics.Sent} replies).",
                    "Wireless interference, congestion, a lossy route, or destination rate limiting.", 70,
                    "Repeat against the gateway and a second external target to narrow the affected segment."));
            if (ping.Statistics.AverageMs is > 150 && ping.Statistics.Received > 0)
                findings.Add(new Finding(EventSeverity.Warning, $"High latency to {ping.Target}",
                    $"Average RTT {ping.Statistics.AverageMs:F1} ms (min {ping.Statistics.MinMs:F1}, max {ping.Statistics.MaxMs:F1}).",
                    "Long route, congestion, Wi-Fi retries, or simply distant servers.", 65,
                    "Compare gateway latency with external latency and repeat at different times of day."));
            if (ping.Statistics.JitterMs is > 30 && ping.Statistics.Received > 1)
                findings.Add(new Finding(EventSeverity.Warning, $"High latency variation to {ping.Target}",
                    $"Jitter (mean absolute consecutive RTT difference) {ping.Statistics.JitterMs:F1} ms.",
                    "Variable congestion, wireless contention, or an unstable route.", 65,
                    "Prefer Ethernet or move closer to the access point; compare gateway jitter against external jitter."));
        }
    }

    private static void AnalyzeDns(SessionAnalysisInput input, List<Finding> findings)
    {
        if (input.DnsResults.Count == 0) return;
        var failed = input.DnsResults.Where(d => !d.Success).ToList();
        var successful = input.DnsResults.Where(d => d.Success).ToList();
        if (failed.Count == input.DnsResults.Count)
            findings.Add(new Finding(EventSeverity.Critical, "All DNS lookups failed",
                string.Join("; ", failed.Take(3).Select(d => $"{d.Name} {d.RecordType} via {d.Resolver}: {d.Error ?? "no answer"}")),
                "Configured resolver unreachable, name does not exist, or outbound DNS is blocked.", 65,
                "Compare system DNS with a public resolver and confirm general connectivity before changing resolver settings."));
        else if (successful.Count > 0 && successful.Max(d => d.ElapsedMs) > 300)
            findings.Add(new Finding(EventSeverity.Informational, "Slow DNS response measured",
                $"Slowest successful query took {successful.Max(d => d.ElapsedMs):F0} ms.",
                "Resolver load, network delay, or slow upstream recursion.", 60,
                "Run a resolver benchmark several times and choose based on measured latency and reliability."));
    }

    private static void AnalyzeHttp(SessionAnalysisInput input, List<Finding> findings)
    {
        foreach (var http in input.HttpResults)
        {
            if (!http.Success)
                findings.Add(new Finding(EventSeverity.Warning, $"HTTP probe failed for {http.Url}",
                    http.Error ?? $"HTTP status {http.StatusCode}. DNS {http.DnsMs:F0} ms, TCP {http.TcpMs:F0} ms, TLS {http.TlsMs:F0} ms.",
                    "Destination down, route blocked, or the site rejecting this client.", 60,
                    "Try a second HTTPS destination and compare the DNS/TCP/TLS phase timings before blaming the ISP."));
            else if (http.TotalMs > 2500)
                findings.Add(new Finding(EventSeverity.Informational, $"Slow HTTP response from {http.Url}",
                    $"Total response time {http.TotalMs:F0} ms (TTFB {http.TtfbMs:F0} ms, {http.ResponseBytes} bytes).",
                    "Server processing delay, high RTT, or large content transfer.", 60,
                    "Compare with another host and repeat to separate server delay from path delay."));
        }
    }

    private static void AnalyzeTraceroutes(SessionAnalysisInput input, List<Finding> findings)
    {
        foreach (var trace in input.Traceroutes)
        {
            var timeoutsAtEnd = 0;
            for (var i = trace.Hops.Count - 1; i >= 0 && trace.Hops[i].TimedOut; i--) timeoutsAtEnd++;
            if (trace.Hops.Count > 0 && timeoutsAtEnd >= 3)
                findings.Add(new Finding(EventSeverity.Warning, $"Traceroute to {trace.Target} ends in {timeoutsAtEnd} silent hops",
                    $"Hops {string.Join(", ", trace.Hops.Skip(Math.Max(0, trace.Hops.Count - timeoutsAtEnd)).Select(h => h.Hop))} did not reply.",
                    "Destination unreachable, or intermediate routers simply drop ICMP time-exceeded messages.", 50,
                    "Traceroute gaps are common and are not proof of failure; correlate with ping and HTTP results."));
            else if (trace.Hops.Count(h => h.TimedOut) > Math.Max(2, trace.Hops.Count / 2) && trace.Hops.Count >= 4)
                findings.Add(new Finding(EventSeverity.Informational, $"Route to {trace.Target} is largely unresponsive",
                    $"{trace.Hops.Count(h => h.TimedOut)} of {trace.Hops.Count} hops timed out.",
                    "Aggressive ICMP filtering along the path.", 45,
                    "Treat hop gaps as inconclusive; rely on end-to-end probes instead."));
        }
    }

    private static void AnalyzeBandwidth(SessionAnalysisInput input, List<Finding> findings)
    {
        var bw = input.Bandwidth;
        if (bw is null) return;
        if (bw.Error is not null)
            findings.Add(new Finding(EventSeverity.Informational, "Bandwidth test did not complete", bw.Error,
                "The public test endpoint is unavailable or blocked on this network.", 70,
                "Retry later or test against an endpoint you control; do not treat this as a speed measurement."));
        else if (bw.DownloadMbps is < 10)
            findings.Add(new Finding(EventSeverity.Warning, "Download throughput below 10 Mbps",
                $"Measured {bw.DownloadMbps:F2} Mbps download ({bw.DownloadBytes} bytes in {bw.DownloadSeconds:F1} s).",
                "Link congestion, radio problems, or an ISP-level limitation.", 60,
                "Repeat with a smaller transfer on a wired connection to separate Wi-Fi factors from the ISP link."));
        if (bw.StabilityPercent is < 70 && bw.Error is null)
            findings.Add(new Finding(EventSeverity.Informational, "Unstable download throughput",
                $"Segment stability score {bw.StabilityPercent:F0}% across measured 1 MB chunks.",
                "Variable congestion or wireless interference during the transfer.", 55,
                "Repeat the test; compare wired versus Wi-Fi."));
    }

    private static void AnalyzeCertificates(SessionAnalysisInput input, List<Finding> findings)
    {
        foreach (var http in input.HttpResults)
        {
            if (http.CertificateExpires.HasValue)
            {
                var days = (http.CertificateExpires.Value - DateTimeOffset.UtcNow).TotalDays;
                if (days < 0)
                    findings.Add(new Finding(EventSeverity.Critical, $"Certificate for {http.Url} has expired",
                        $"Certificate expired {Math.Abs(days):F0} day(s) ago ({http.CertificateExpires:yyyy-MM-dd}).",
                        "The site renewed late, or the endpoint is not the genuine server.", 85,
                        "Do not submit sensitive data to this site until its certificate is valid again."));
                else if (days < 14)
                    findings.Add(new Finding(EventSeverity.Informational, $"Certificate for {http.Url} expires soon",
                        $"{days:F0} day(s) remaining (expires {http.CertificateExpires:yyyy-MM-dd}).",
                        "Routine certificate lifecycle.", 90,
                        "No user action needed; site operators renew automatically in most cases."));
            }
        }
    }

    private static void AnalyzeMonitoringWindow(SessionAnalysisInput input, List<Finding> findings)
    {
        if (input.MonitorSamples.Count < 2) return;
        var outageSamples = input.MonitorSamples.Count(s => !s.InternetUp);
        var outagePercent = outageSamples * 100.0 / input.MonitorSamples.Count;
        if (outagePercent > 0)
            findings.Add(new Finding(outagePercent > 10 ? EventSeverity.Critical : EventSeverity.Warning,
                "Internet availability below 100% during the monitoring window",
                $"{outageSamples} of {input.MonitorSamples.Count} samples lost Internet reachability ({outagePercent:F1}%).",
                "Intermittent WAN outage, unstable uplink, or power/save issues on the router.", 75,
                "Check the event timeline for exact outage windows and correlate with ISP status."));
        if (input.HistoricalInternetLatencyMs.Count >= 20)
        {
            var baseline = input.HistoricalInternetLatencyMs.Average();
            var current = input.MonitorSamples.Where(s => s.InternetMs.HasValue).Select(s => s.InternetMs!.Value).ToList();
            if (current.Count >= 5 && baseline > 0 && current.Average() > baseline * 1.5)
                findings.Add(new Finding(EventSeverity.Warning, "Latency is elevated versus the historical baseline",
                    $"Current average {current.Average():F0} ms versus historical baseline {baseline:F0} ms.",
                    "New congestion, route change, or ISP-side degradation.", 55,
                    "Run a traceroute and compare against a previous session in History."));
        }
    }
}

public static class StabilityCalculator
{
    /// <summary>0-100 rolling stability for a monitoring window.</summary>
    public static double Compute(IReadOnlyList<MonitorSampleModel> samples)
    {
        if (samples.Count == 0) return 0;
        var availability = samples.Count(s => s.InternetUp) * 100.0 / samples.Count;
        var latencies = samples.Where(s => s.InternetMs.HasValue).Select(s => s.InternetMs!.Value).ToList();
        var jitter = Core.Statistics.Statistics.Jitter(latencies) ?? 0;
        var avg = Core.Statistics.Statistics.Average(latencies);
        return Math.Clamp(availability * 0.6 + Core.Statistics.Statistics.StabilityPercent(100 - availability, jitter, avg) * 0.4, 0, 100);
    }
}
