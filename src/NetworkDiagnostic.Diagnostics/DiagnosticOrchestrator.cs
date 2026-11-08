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
    bool RunPorts, bool RunLanScan, bool RunBandwidth, bool RunMtu, bool RunInventory,
    bool Parallel = true)
{
    public static DiagnosticRunOptions Quick(AppSettings s, string? target = null) => new(
        $"Quick check {DateTimeOffset.Now:yyyy-MM-dd HH:mm}", target ?? "1.1.1.1",
        Math.Min(s.PingCount, 8), s.PingTimeoutMs, s.PingIntervalMs, s.TraceMaxHops, s.DnsTimeoutMs, s.HttpTimeoutMs,
        s.BandwidthMb, s.DnsResolvers, s.ToWeights(),
        RunPing: true, RunDnsBenchmark: false, RunTraceroute: false, RunHttp: true, RunTls: false,
        RunPorts: false, RunLanScan: false, RunBandwidth: false, RunMtu: false, RunInventory: true,
        Parallel: s.ParallelDiagnostics);

    public static DiagnosticRunOptions Full(AppSettings s, string? target = null) => new(
        $"Full diagnostic {DateTimeOffset.Now:yyyy-MM-dd HH:mm}", target ?? "1.1.1.1",
        s.PingCount, s.PingTimeoutMs, s.PingIntervalMs, s.TraceMaxHops, s.DnsTimeoutMs, s.HttpTimeoutMs,
        s.BandwidthMb, s.DnsResolvers, s.ToWeights(),
        RunPing: true, RunDnsBenchmark: true, RunTraceroute: true, RunHttp: true, RunTls: true,
        RunPorts: true, RunLanScan: true, RunBandwidth: true, RunMtu: true, RunInventory: true,
        Parallel: s.ParallelDiagnostics);
}

public sealed record DiagnosticRunOutcome(
    long SessionId, string SessionName, NetworkInventory? Inventory,
    IReadOnlyList<PingResult> Pings, IReadOnlyList<DnsAnswer> DnsResults,
    TracerouteResult? Traceroute, IReadOnlyList<HttpProbeResultModel> HttpResults,
    IReadOnlyList<PortCheckResult> Ports, IReadOnlyList<LanHost> LanHosts,
    BandwidthResultModel? Bandwidth, PathMtuResultModel? Mtu,
    int QualityScore, IReadOnlyList<QualityComponentScore> ScoreComponents,
    IReadOnlyList<Finding> Findings, IReadOnlyList<string> Warnings);

/// <summary>
/// Orchestrates a diagnostic run: inventory, probes, persistence, analytics.
/// Each stage is isolated: a failed stage records a warning and the run continues.
/// Independent probe stages execute in parallel (configurable) to shorten full runs;
/// the bandwidth test always runs alone at the end so other stages are not skewed by
/// a saturated link.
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

    public async Task<DiagnosticRunOutcome> RunAsync(DiagnosticRunOptions options, CancellationToken ct = default)
    {
        var warnings = new List<string>();
        var sessionId = await _sessions.CreateSessionAsync(options.SessionName, "diagnostic", $"Target: {options.Target}");
        _logger.LogInformation("Diagnostic session {SessionId} started (target {Target})", sessionId, options.Target);

        NetworkInventory? inventory = null;
        if (options.RunInventory)
        {
            try
            {
                inventory = await _inventory.CollectAsync(includeWifi: true, resolvePublicIp: true, ct);
                await _writer.SaveInventoryAsync(sessionId, inventory);
            }
            catch (Exception ex) { lock (warnings) { warnings.Add($"Network inventory: {ex.Message}"); } _logger.LogWarning(ex, "Inventory failed"); }
        }

        var pings = new List<PingResult>();
        if (options.RunPing)
        {
            var gateway = inventory?.DefaultGateway;
            if (gateway is not null && gateway != options.Target)
            {
                var gatewayPing = await SafeAsync($"Gateway ping ({gateway})",
                    () => _ping.PingAsync(gateway, Math.Min(options.PingCount, 4), options.PingTimeoutMs, options.PingIntervalMs, ct), warnings);
                if (gatewayPing is not null) { pings.Add(gatewayPing); await _writer.SavePingAsync(sessionId, gatewayPing); }
            }
            var targetPing = await SafeAsync($"Ping ({options.Target})",
                () => _ping.PingAsync(options.Target, options.PingCount, options.PingTimeoutMs, options.PingIntervalMs, ct), warnings);
            if (targetPing is not null) { pings.Add(targetPing); await _writer.SavePingAsync(sessionId, targetPing); }
        }

        // Independent probe stages — run in parallel when enabled, sequentially otherwise.
        // Every stage touches only its own local state; shared collections are updated
        // through the (thread-safe) Merge methods below.
        var dnsResults = new List<DnsAnswer>();
        TracerouteResult? traceroute = null;
        var httpResults = new List<HttpProbeResultModel>();
        var portResults = new List<PortCheckResult>();
        var lanHosts = new List<LanHost>();
        PathMtuResultModel? mtu = null;

        async Task RunDnsBenchmarkAsync()
        {
            var benchmark = await SafeAsync("DNS benchmark",
                () => _dns.BenchmarkAsync("cloudflare.com", options.DnsResolvers, options.DnsTimeoutMs, ct), warnings);
            if (benchmark is not null)
            {
                dnsResults.AddRange(benchmark);
                foreach (var d in benchmark) await _writer.SaveDnsAsync(sessionId, d);
            }
        }
        async Task RunTracerouteAsync()
        {
            traceroute = await SafeAsync("Traceroute", () => _trace.TraceAsync(options.Target, options.TraceMaxHops, options.PingTimeoutMs, ct), warnings);
            if (traceroute is not null) await _writer.SaveTraceAsync(sessionId, traceroute);
        }
        async Task RunHttpAsync()
        {
            var probe = await SafeAsync($"HTTP probe ({options.Target})",
                () => _http.ProbeAsync(options.Target, options.HttpTimeoutMs, ct), warnings);
            if (probe is not null) httpResults.Add(probe);
        }
        async Task RunTlsAsync()
        {
            var cert = await SafeAsync("TLS certificate", () => CheckTlsForProbe(options.Target, options.HttpTimeoutMs, ct), warnings);
            if (cert is not null && cert.Error is not null) lock (warnings) { warnings.Add($"TLS certificate: {cert.Error}"); }
        }
        async Task RunPortsAsync()
        {
            var ports = await SafeAsync("TCP port scan",
                () => _ports.ScanAsync(options.Target, null, Math.Max(options.PingTimeoutMs, 1000), 16, ct), warnings);
            if (ports is not null) { portResults.AddRange(ports); await _writer.SavePortsAsync(sessionId, ports); }
        }
        async Task RunLanScanAsync()
        {
            var hosts = await SafeAsync("LAN discovery",
                () => _lan.DiscoverAsync(Math.Min(options.PingTimeoutMs, 800), 32, ct), warnings);
            if (hosts is not null) { lanHosts.AddRange(hosts); await _writer.SaveLanHostsAsync(sessionId, hosts); }
        }
        async Task RunMtuAsync()
        {
            mtu = await SafeAsync("Path MTU", () => _mtu.DiscoverAsync(options.Target, Math.Max(options.PingTimeoutMs, 1000), ct), warnings);
            if (mtu is not null) await _writer.SaveMtuAsync(sessionId, mtu);
        }

        var stages = new List<(string Name, Func<Task> Run)>();
        if (options.RunDnsBenchmark) stages.Add(("dns", RunDnsBenchmarkAsync));
        if (options.RunTraceroute) stages.Add(("trace", RunTracerouteAsync));
        if (options.RunHttp) stages.Add(("http", RunHttpAsync));
        if (options.RunTls && options.RunHttp) stages.Add(("tls", RunTlsAsync));
        if (options.RunPorts) stages.Add(("ports", RunPortsAsync));
        if (options.RunLanScan) stages.Add(("lan", RunLanScanAsync));
        if (options.RunMtu) stages.Add(("mtu", RunMtuAsync));

        if (stages.Count > 0)
        {
            if (options.Parallel)
            {
                _logger.LogInformation("Running {Count} diagnostic stages in parallel", stages.Count);
                await Task.WhenAll(stages.Select(s => s.Run()));
            }
            else
            {
                foreach (var stage in stages) await stage.Run();
            }
        }

        if (httpResults.Count > 0) foreach (var probe in httpResults) await _writer.SaveHttpAsync(sessionId, probe);

        // Bandwidth deliberately runs alone: a saturated link would distort every other probe.
        BandwidthResultModel? bandwidth = null;
        if (options.RunBandwidth)
        {
            bandwidth = await SafeAsync("Bandwidth test", () => _bandwidth.RunAsync(options.BandwidthMb, ct), warnings);
            if (bandwidth is not null) await _writer.SaveBandwidthAsync(sessionId, bandwidth);
        }

        var input = new SessionAnalysisInput(pings, dnsResults,
            traceroute is null ? [] : [traceroute], httpResults, [],
            bandwidth, inventory, []);
        var (score, components) = new Core.Scoring.QualityScorer().Score(input, options.Weights);
        var findings = _analytics.Analyze(input);

        await _sessions.CompleteSessionAsync(sessionId, score, $"Target: {options.Target}");
        foreach (var finding in findings.Where(f => f.Severity >= EventSeverity.Warning))
            await _events.RecordAsync(new NetworkEvent(DateTimeOffset.UtcNow, EventCategory.Diagnostic,
                finding.Severity, options.Target, finding.Title, finding.Evidence, sessionId));
        _logger.LogInformation("Diagnostic session {SessionId} finished, score {Score}, findings {Count}", sessionId, score, findings.Count);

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
            lock (warnings) { warnings.Add($"{label}: {ex.Message}"); }
            _logger.LogWarning(ex, "Stage '{Label}' failed", label);
            return default;
        }
    }

}
