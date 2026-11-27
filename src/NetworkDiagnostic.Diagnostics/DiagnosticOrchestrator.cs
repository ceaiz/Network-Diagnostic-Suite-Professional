using System.Globalization;
using System.Diagnostics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Network;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Infrastructure.Repositories;
using Microsoft.Extensions.Logging;

namespace NetworkDiagnostic.Diagnostics;

public sealed record DiagnosticRunOptions(
    string SessionName, string Target, int PingCount, int PingTimeoutMs, int PingIntervalMs,
    int TraceMaxHops, int DnsTimeoutMs, int HttpTimeoutMs, int BandwidthMb,
    IReadOnlyList<string> DnsResolvers, ScoringWeights Weights,
    bool RunPing, bool RunDnsBenchmark, bool RunTraceroute, bool RunHttp, bool RunTls,
    bool RunPorts, bool RunLanScan, bool RunBandwidth, bool RunMtu, bool RunInventory)
{
    public static DiagnosticRunOptions Quick(AppSettings s, string? target = null) => new(
        $"Quick check {DateTimeOffset.Now:yyyy-MM-dd HH:mm}", target ?? "1.1.1.1",
        Math.Min(s.PingCount, 8), s.PingTimeoutMs, s.PingIntervalMs, s.TraceMaxHops, s.DnsTimeoutMs, s.HttpTimeoutMs,
        s.BandwidthMb, s.DnsResolvers, s.ToWeights(),
        RunPing: true, RunDnsBenchmark: false, RunTraceroute: false, RunHttp: true, RunTls: false,
        RunPorts: false, RunLanScan: false, RunBandwidth: false, RunMtu: false, RunInventory: true);

    public static DiagnosticRunOptions Full(AppSettings s, string? target = null) => new(
        $"Full diagnostic {DateTimeOffset.Now:yyyy-MM-dd HH:mm}", target ?? "1.1.1.1",
        s.PingCount, s.PingTimeoutMs, s.PingIntervalMs, s.TraceMaxHops, s.DnsTimeoutMs, s.HttpTimeoutMs,
        s.BandwidthMb, s.DnsResolvers, s.ToWeights(),
        RunPing: true, RunDnsBenchmark: true, RunTraceroute: true, RunHttp: true, RunTls: true,
        RunPorts: true, RunLanScan: true, RunBandwidth: true, RunMtu: true, RunInventory: true);
}

public sealed record DiagnosticRunOutcome(
    long SessionId, string SessionName, NetworkInventory? Inventory,
    IReadOnlyList<PingResult> Pings, IReadOnlyList<DnsAnswer> DnsResults,
    TracerouteResult? Traceroute, IReadOnlyList<HttpProbeResultModel> HttpResults,
    IReadOnlyList<PortCheckResult> Ports, IReadOnlyList<LanHost> LanHosts,
    BandwidthResultModel? Bandwidth, PathMtuResultModel? Mtu,
    int QualityScore, IReadOnlyList<QualityComponentScore> ScoreComponents,
    IReadOnlyList<Finding> Findings, IReadOnlyList<string> Warnings);

public enum DiagnosticStageState { Running, Completed, Failed }

/// <summary>Live progress event raised by the orchestrator for every stage transition.</summary>
public sealed record DiagnosticStageUpdate(string Stage, DiagnosticStageState State, string Detail, double DurationMs);

/// <summary>
/// Orchestrates a diagnostic run: inventory, probes, persistence, analytics.
/// Each stage is isolated: a failed stage records a warning and the run continues.
/// Raises <see cref="StageProgress"/> so the UI can show per-test live status.
/// </summary>
public sealed class DiagnosticOrchestrator
{
    private readonly IPingService _ping;
    private readonly IDnsService _dns;
    private readonly ITracerouteService _trace;
    private readonly ITcpPortService _ports;
    private readonly IHttpProbeService _http;
    private readonly ILanDiscoveryService _lan;
    private readonly IBandwidthTestService _bandwidth;
    private readonly IPathMtuService _mtu;
    private readonly INetworkInventoryService _inventory;
    private readonly IAnalyticsEngine _analytics;
    private readonly IEventRecorder _events;
    private readonly ISessionStore _sessions;
    private readonly MeasurementWriter _writer;
    private readonly ILogger<DiagnosticOrchestrator> _logger;

    public DiagnosticOrchestrator(IPingService ping, IDnsService dns, ITracerouteService trace,
        ITcpPortService ports, IHttpProbeService http, ILanDiscoveryService lan,
        IBandwidthTestService bandwidth, IPathMtuService mtu, INetworkInventoryService inventory,
        IAnalyticsEngine analytics, IEventRecorder events, ISessionStore sessions,
        MeasurementWriter writer, ILogger<DiagnosticOrchestrator> logger)
    {
        _ping = ping; _dns = dns; _trace = trace; _ports = ports; _http = http; _lan = lan;
        _bandwidth = bandwidth; _mtu = mtu; _inventory = inventory; _analytics = analytics;
        _events = events; _sessions = sessions; _writer = writer; _logger = logger;
    }

    /// <summary>Raised on the calling context for every stage start/finish/failure.</summary>
    public event EventHandler<DiagnosticStageUpdate>? StageProgress;

    private void Report(string stage, DiagnosticStageState state, string detail, double durationMs = 0)
    {
        // v2.5 audit fix: a throwing progress subscriber must not abort the
        // run (the engines fault-isolate their event raisers the same way).
        try { StageProgress?.Invoke(this, new DiagnosticStageUpdate(stage, state, detail, durationMs)); }
        catch (Exception ex) { _logger.LogWarning(ex, "StageProgress subscriber threw for stage '{Stage}'", stage); }
    }

    public async Task<DiagnosticRunOutcome> RunAsync(DiagnosticRunOptions options, CancellationToken ct = default)
    {
        var warnings = new List<string>();
        var sessionId = await _sessions.CreateSessionAsync(options.SessionName, "diagnostic", $"Target: {options.Target}");
        _logger.LogInformation("Diagnostic session {SessionId} started (target {Target})", sessionId, options.Target);
        var completed = false;
        try
        {
            var outcome = await RunStagesAsync(sessionId, options, warnings, ct);
            await _sessions.CompleteSessionAsync(sessionId, outcome.QualityScore, $"Target: {options.Target}");
            completed = true;
            return outcome;
        }
        finally
        {
            if (!completed)
            {
                // v2.5 audit fix: a cancelled or faulted run used to leave
                // its session row open forever (EndedAt == null) — only the
                // stage operations were fault-isolated, not the saves and
                // completion between them. Close the session on every exit
                // path; a failure here must not mask the run's own outcome.
                try { await _sessions.CompleteSessionAsync(sessionId, null, $"Target: {options.Target} (run ended early)"); }
                catch (Exception ex) { _logger.LogWarning(ex, "Failed to close diagnostic session {SessionId} on the early-exit path", sessionId); }
            }
        }
    }

    private async Task<DiagnosticRunOutcome> RunStagesAsync(long sessionId, DiagnosticRunOptions options, List<string> warnings, CancellationToken ct)
    {
        NetworkInventory? inventory = null;
        if (options.RunInventory)
        {
            var watch = Stopwatch.StartNew();
            Report("Network inventory", DiagnosticStageState.Running, "Collecting adapters, routes, ARP and Wi-Fi info…");
            try
            {
                inventory = await _inventory.CollectAsync(includeWifi: true, resolvePublicIp: true, ct);
                await _writer.SaveInventoryAsync(sessionId, inventory);
                Report("Network inventory", DiagnosticStageState.Completed,
                    $"{inventory.Adapters.Count} adapter(s), gateway {(inventory.DefaultGateway ?? "n/a")}, public IP {(inventory.PublicIp ?? "unresolved")}", watch.Elapsed.TotalMilliseconds);
            }
            catch (Exception ex)
            {
                warnings.Add($"Network inventory: {ex.Message}");
                _logger.LogWarning(ex, "Inventory failed");
                Report("Network inventory", DiagnosticStageState.Failed, ex.Message, watch.Elapsed.TotalMilliseconds);
            }
        }

        var pings = new List<PingResult>();
        if (options.RunPing)
        {
            var watch = Stopwatch.StartNew();
            Report("Ping", DiagnosticStageState.Running, $"Pinging {options.Target} ({options.PingCount} packets)…");
            var gateway = inventory?.DefaultGateway;
            PingResult? gatewayPing = null;
            if (gateway is not null && gateway != options.Target)
            {
                gatewayPing = await SafeAsync($"Gateway ping ({gateway})",
                    () => _ping.PingAsync(gateway, Math.Min(options.PingCount, 4), options.PingTimeoutMs, options.PingIntervalMs, ct), warnings);
                if (gatewayPing is not null) { pings.Add(gatewayPing); await SafeSaveAsync("Gateway ping", () => _writer.SavePingAsync(sessionId, gatewayPing), warnings); }
            }
            var targetPing = await SafeAsync($"Ping ({options.Target})",
                () => _ping.PingAsync(options.Target, options.PingCount, options.PingTimeoutMs, options.PingIntervalMs, ct), warnings);
            if (targetPing is not null)
            {
                pings.Add(targetPing);
                await SafeSaveAsync("Ping", () => _writer.SavePingAsync(sessionId, targetPing), warnings);
                var st = targetPing.Statistics;
                // v2.5 audit fix: this used pings[0] as "gateway avg", but
                // when the gateway ping was skipped/failed pings[0] IS the
                // target ping — the report misattributed the target's
                // average to the gateway.
                Report("Ping", DiagnosticStageState.Completed,
                    $"Target avg {st.AverageMs?.ToString("F1", CultureInfo.InvariantCulture) ?? "-"} ms, loss {st.PacketLossPercent:F0}% · gateway avg {gatewayPing?.Statistics.AverageMs?.ToString("F1", CultureInfo.InvariantCulture) ?? "n/a"} ms", watch.Elapsed.TotalMilliseconds);
            }
            else Report("Ping", DiagnosticStageState.Failed, "Ping stage returned no result", watch.Elapsed.TotalMilliseconds);
        }

        var dnsResults = new List<DnsAnswer>();
        if (options.RunDnsBenchmark)
        {
            var watch = Stopwatch.StartNew();
            Report("DNS benchmark", DiagnosticStageState.Running, $"Querying {options.DnsResolvers.Count} resolvers in parallel…");
            var benchmark = await SafeAsync("DNS benchmark",
                () => _dns.BenchmarkAsync("cloudflare.com", options.DnsResolvers, options.DnsTimeoutMs, ct), warnings);
            if (benchmark is not null)
            {
                dnsResults.AddRange(benchmark);
                foreach (var d in benchmark) await SafeSaveAsync("DNS benchmark", () => _writer.SaveDnsAsync(sessionId, d), warnings);
                var best = benchmark.Where(b => b.Success).OrderBy(b => b.ElapsedMs).FirstOrDefault();
                Report("DNS benchmark", DiagnosticStageState.Completed,
                    best is null ? "No resolver answered." : $"Fastest: {best.Resolver} ({best.ElapsedMs:F0} ms)", watch.Elapsed.TotalMilliseconds);
            }

            // v2.2.0: encrypted resolvers (DoH/DoT) from the catalog — only the
            // providers with published endpoints (Cloudflare/Google/Quad9) —
            // appended to the same result set so reports compare them directly
            // with the plain-UDP resolvers above.
            var encryptedWatch = Stopwatch.StartNew();
            Report("DNS over HTTPS/TLS", DiagnosticStageState.Running, "Querying encrypted resolvers (DoH/DoT)…");
            using var encrypted = new EncryptedDnsResolver();
            var encryptedResults = new List<DnsAnswer>();
            foreach (var resolver in KnownDnsResolvers.All)
            {
                if (resolver.DohEndpoint is not null)
                {
                    var doh = await SafeAsync($"DoH ({resolver.Name})",
                        () => encrypted.QueryDohAsync(resolver, "cloudflare.com", "A", options.DnsTimeoutMs, ct), warnings);
                    if (doh is not null) encryptedResults.Add(doh);
                }
                if (resolver.DotHostname is not null)
                {
                    var dot = await SafeAsync($"DoT ({resolver.Name})",
                        () => encrypted.QueryDotAsync(resolver, "cloudflare.com", "A", options.DnsTimeoutMs, ct), warnings);
                    if (dot is not null) encryptedResults.Add(dot);
                }
            }
            dnsResults.AddRange(encryptedResults);
            foreach (var d in encryptedResults) await SafeSaveAsync("DNS over HTTPS/TLS", () => _writer.SaveDnsAsync(sessionId, d), warnings);
            var bestEncrypted = encryptedResults.Where(b => b.Success).OrderBy(b => b.ElapsedMs).FirstOrDefault();
            Report("DNS over HTTPS/TLS", DiagnosticStageState.Completed,
                bestEncrypted is null ? "No encrypted resolver answered." : $"Fastest: {bestEncrypted.Resolver} ({bestEncrypted.ElapsedMs:F0} ms)",
                encryptedWatch.Elapsed.TotalMilliseconds);

            // v2.2.0: DNS leak check — compares what the configured adapter DNS
            // servers answer with what the OS system-resolver path answers.
            // This is a configured-vs-answering comparison only; it cannot see
            // the egress resolver of upstream forwarders (see LIMITATIONS.md).
            var configuredServers = inventory?.Adapters
                .SelectMany(a => a.DnsServers)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? [];
            if (configuredServers.Count > 0)
            {
                var leak = await SafeAsync("DNS leak check",
                    () => DnsLeakCheck.CheckAsync("cloudflare.com", configuredServers,
                        (server, c) => _dns.QueryAsync("cloudflare.com", "A", server, options.DnsTimeoutMs, c),
                        c => _dns.QueryAsync("cloudflare.com", "A", null, options.DnsTimeoutMs, c),
                        ct), warnings);
                if (leak is not null)
                    Report("DNS leak check", DiagnosticStageState.Completed, $"{leak.Verdict}: {leak.Detail}", encryptedWatch.Elapsed.TotalMilliseconds);

                // v2.8.0 (item 24): real egress check on top of the answer
                // comparison above — the myaddr probe name's A record IS the
                // egress resolver's address as seen by the authoritative
                // server, so a system path that bypasses the configured
                // servers is detected by identity, not by answer content.
                var egress = await SafeAsync("DNS leak check (resolver egress)",
                    () => DnsEgressLeakCheck.CheckAsync(configuredServers,
                        (server, c) => _dns.QueryAsync(DnsEgressLeakCheck.EgressProbeName, "A", server, options.DnsTimeoutMs, c),
                        c => _dns.QueryAsync(DnsEgressLeakCheck.EgressProbeName, "A", null, options.DnsTimeoutMs, c),
                        ct), warnings);
                if (egress is not null)
                    Report("DNS leak check (resolver egress)", DiagnosticStageState.Completed, $"{egress.Verdict}: {egress.Detail}", encryptedWatch.Elapsed.TotalMilliseconds);
            }
            else
            {
                Report("DNS leak check", DiagnosticStageState.Completed,
                    "Inconclusive: no adapter DNS servers were collected (the Network inventory stage provides them).", encryptedWatch.Elapsed.TotalMilliseconds);
            }
        }

        TracerouteResult? traceroute = null;
        if (options.RunTraceroute)
        {
            var watch = Stopwatch.StartNew();
            Report("Traceroute", DiagnosticStageState.Running, $"Tracing up to {options.TraceMaxHops} hops…");
            traceroute = await SafeAsync("Traceroute", () => _trace.TraceAsync(options.Target, options.TraceMaxHops, options.PingTimeoutMs, ct), warnings);
            if (traceroute is not null)
            {
                await SafeSaveAsync("Traceroute", () => _writer.SaveTraceAsync(sessionId, traceroute), warnings);
                var hops = traceroute.Hops.Count(h => !h.TimedOut);
                Report("Traceroute", DiagnosticStageState.Completed, $"{hops} of {traceroute.Hops.Count} hops responded", watch.Elapsed.TotalMilliseconds);
            }
        }

        var httpResults = new List<HttpProbeResultModel>();
        if (options.RunHttp)
        {
            var watch = Stopwatch.StartNew();
            Report("HTTP probe", DiagnosticStageState.Running, $"Probing {options.Target}…");
            var probe = await SafeAsync($"HTTP probe ({options.Target})",
                () => _http.ProbeAsync(options.Target, options.HttpTimeoutMs, ct), warnings);
            if (probe is not null)
            {
                httpResults.Add(probe);
                await SafeSaveAsync("HTTP probe", () => _writer.SaveHttpAsync(sessionId, probe), warnings);
                Report("HTTP probe", DiagnosticStageState.Completed,
                    probe.Success ? $"HTTP {(probe.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? "?")} in {probe.TotalMs:F0} ms" : $"Failed: {probe.Error}", watch.Elapsed.TotalMilliseconds);
            }
        }
        if (options.RunTls)
        {
            // v2.9.0 (Part C, finding 25): this stage used to be gated on
            // httpResults.Count > 0, so selecting TLS without HTTP made
            // the stage silently vanish — no output, no skip note. The
            // check only needs the target host, so it now runs standalone;
            // a non-HTTPS target fails through SafeAsync as a visible
            // warning + Failed report instead of silence.
            var watch = Stopwatch.StartNew();
            Report("TLS certificate", DiagnosticStageState.Running, "Validating the TLS certificate chain…");
            var cert = await SafeAsync("TLS certificate",
                () => CheckTlsForProbe(options.Target, options.HttpTimeoutMs, ct), warnings);
            if (cert is not null)
            {
                if (cert.Error is not null) warnings.Add($"TLS certificate: {cert.Error}");
                var expiry = cert.DaysRemaining.HasValue ? $", expires in {cert.DaysRemaining} day(s)" : "";
                Report("TLS certificate", DiagnosticStageState.Completed,
                    cert.Error is null ? $"{cert.TlsVersion ?? "TLS"}{expiry}" : cert.Error, watch.Elapsed.TotalMilliseconds);
            }
            else
            {
                Report("TLS certificate", DiagnosticStageState.Failed, "TLS stage returned no result", watch.Elapsed.TotalMilliseconds);
            }
        }

        var portResults = new List<PortCheckResult>();
        if (options.RunPorts)
        {
            var watch = Stopwatch.StartNew();
            Report("TCP port scan", DiagnosticStageState.Running, "Checking common ports (16 concurrent probes)…");
            var ports = await SafeAsync("TCP port scan",
                () => _ports.ScanAsync(options.Target, null, Math.Max(options.PingTimeoutMs, 1000), 16, ct), warnings);
            if (ports is not null)
            {
                portResults.AddRange(ports);
                await SafeSaveAsync("TCP port scan", () => _writer.SavePortsAsync(sessionId, ports), warnings);
                Report("TCP port scan", DiagnosticStageState.Completed,
                    $"{ports.Count(p => p.State == PortState.Open)} open of {ports.Count} checked", watch.Elapsed.TotalMilliseconds);
            }
        }

        var lanHosts = new List<LanHost>();
        if (options.RunLanScan)
        {
            var watch = Stopwatch.StartNew();
            Report("LAN discovery", DiagnosticStageState.Running, "Pinging the local /24 subnet…");
            var hosts = await SafeAsync("LAN discovery",
                () => _lan.DiscoverAsync(Math.Min(options.PingTimeoutMs, 800), 32, ct), warnings);
            if (hosts is not null)
            {
                lanHosts.AddRange(hosts);
                await SafeSaveAsync("LAN discovery", () => _writer.SaveLanHostsAsync(sessionId, hosts), warnings);
                Report("LAN discovery", DiagnosticStageState.Completed,
                    $"{hosts.Count(h => h.Responded)} device(s) responded", watch.Elapsed.TotalMilliseconds);
            }
        }

        BandwidthResultModel? bandwidth = null;
        if (options.RunBandwidth)
        {
            var watch = Stopwatch.StartNew();
            Report("Bandwidth test", DiagnosticStageState.Running, $"Measuring download/upload ({options.BandwidthMb} MB)…");
            bandwidth = await SafeAsync("Bandwidth test", () => _bandwidth.RunAsync(options.BandwidthMb, ct), warnings);
            if (bandwidth is not null)
            {
                await SafeSaveAsync("Bandwidth test", () => _writer.SaveBandwidthAsync(sessionId, bandwidth), warnings);
                Report("Bandwidth test", DiagnosticStageState.Completed,
                    $"↓ {bandwidth.DownloadMbps?.ToString("F1", CultureInfo.InvariantCulture) ?? "-"} Mbps · ↑ {bandwidth.UploadMbps?.ToString("F1", CultureInfo.InvariantCulture) ?? "-"} Mbps", watch.Elapsed.TotalMilliseconds);
            }
        }

        PathMtuResultModel? mtu = null;
        if (options.RunMtu)
        {
            var watch = Stopwatch.StartNew();
            Report("Path MTU", DiagnosticStageState.Running, "Binary-searching the path MTU…");
            mtu = await SafeAsync("Path MTU", () => _mtu.DiscoverAsync(options.Target, Math.Max(options.PingTimeoutMs, 1000), ct), warnings);
            if (mtu is not null)
            {
                await SafeSaveAsync("Path MTU", () => _writer.SaveMtuAsync(sessionId, mtu), warnings);
                Report("Path MTU", DiagnosticStageState.Completed, mtu.Success ? $"Estimated MTU {mtu.EstimatedMtu}" : mtu.Detail, watch.Elapsed.TotalMilliseconds);
            }
        }

        Report("Analysis", DiagnosticStageState.Running, "Scoring quality and generating findings…");
        var input = new SessionAnalysisInput(pings, dnsResults,
            traceroute is null ? [] : [traceroute], httpResults, [],
            bandwidth, inventory, []);
        var (score, components) = new Core.Scoring.QualityScorer().Score(input, options.Weights);
        var findings = _analytics.Analyze(input);

        // Session completion itself happens in RunAsync (v2.5 audit fix:
        // it is the single completion point, with an early-exit fallback).
        foreach (var finding in findings.Where(f => f.Severity >= EventSeverity.Warning))
            await SafeSaveAsync("Analysis", () => _events.RecordAsync(new NetworkEvent(DateTimeOffset.UtcNow, EventCategory.Diagnostic,
                finding.Severity, options.Target, finding.Title, finding.Evidence, sessionId)), warnings);
        _logger.LogInformation("Diagnostic session {SessionId} finished, score {Score}, findings {Count}", sessionId, score, findings.Count);
        Report("Analysis", DiagnosticStageState.Completed, $"Quality {score}/100 · {findings.Count} finding(s)");

        return new DiagnosticRunOutcome(sessionId, options.SessionName, inventory, pings, dnsResults,
            traceroute, httpResults, portResults, lanHosts, bandwidth, mtu, score, components, findings, warnings);
    }

    private async Task<TlsCertificateInfo> CheckTlsForProbe(string target, int timeoutMs, CancellationToken ct)
    {
        var normalized = HttpProbeService.NormalizeUrl(target);
        var uri = new Uri(normalized);
        if (uri.Scheme != "https") throw new InvalidOperationException("TLS check requires an HTTPS target.");
        return await _http.CheckCertificateAsync(uri.Host, uri.Port, Math.Max(timeoutMs, 4000), ct);
    }

    /// <summary>v2.9.0 (Part C, finding 12): persistence between stages
    /// gets the SAME fault isolation as the probes. A failed save used to
    /// throw out of RunStagesAsync — the caller got an exception and NO
    /// outcome, discarding every stage's results, contradicting this
    /// class's contract ("a failed stage records a warning and the run
    /// continues"). A failed save now records a warning; the run's
    /// in-memory results still reach the caller.</summary>
    private async Task SafeSaveAsync(string label, Func<Task> save, List<string> warnings)
    {
        try
        {
            await save();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            warnings.Add($"{label} (save): {ex.Message}");
            _logger.LogWarning(ex, "Save for '{Label}' failed", label);
        }
    }

    private async Task<T?> SafeAsync<T>(string label, Func<Task<T>> operation, List<string> warnings)
    {
        try
        {
            _logger.LogInformation("Stage '{Label}' started", label);
            var result = await operation();
            _logger.LogInformation("Stage '{Label}' completed", label);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            warnings.Add($"{label}: {ex.Message}");
            _logger.LogWarning(ex, "Stage '{Label}' failed", label);
            return default;
        }
    }

}
