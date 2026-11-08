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

/// <summary>
/// Orchestrates a diagnostic run: inventory, probes, persistence, analytics.
/// Each stage is isolated: a failed stage records a warning and the run continues.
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
            catch (Exception ex) { warnings.Add($"Network inventory: {ex.Message}"); _logger.LogWarning(ex, "Inventory failed"); }
        }

        // ---- Stage groups (v1.2.0): light independent probes run concurrently; the
        // bandwidth test deliberately runs alone so the measurement stays accurate.
        // Persistence is serialized afterwards to keep SQLite single-writer.
        var pings = new List<PingResult>();
        var dnsResults = new List<DnsAnswer>();
        var httpResults = new List<HttpProbeResultModel>();
        var portResults = new List<PortCheckResult>();
        var traceroute = default(TracerouteResult);
        var lanHosts = new List<LanHost>();
        var bandwidth = default(BandwidthResultModel);
        var mtu = default(PathMtuResultModel);

        // Group 1 — ping ∥ DNS ∥ HTTP ∥ ports
        var pingStage = StageAsync("Ping", ct, async () =>
        {
            var list = new List<PingResult>();
            var gateway = inventory?.DefaultGateway;
            if (gateway is not null && gateway != options.Target)
            {
                var gatewayPing = await _ping.PingAsync(gateway, Math.Min(options.PingCount, 4), options.PingTimeoutMs, options.PingIntervalMs, ct);
                list.Add(gatewayPing);
            }
            var targetPing = await _ping.PingAsync(options.Target, options.PingCount, options.PingTimeoutMs, options.PingIntervalMs, ct);
            list.Add(targetPing);
            return list;
        }, options.RunPing);
        var dnsStage = StageAsync("DNS benchmark", ct,
            () => _dns.BenchmarkAsync("cloudflare.com", options.DnsResolvers, options.DnsTimeoutMs, ct), options.RunDnsBenchmark);
        var httpStage = StageAsync($"HTTP probe ({options.Target})", ct,
            () => _http.ProbeAsync(options.Target, options.HttpTimeoutMs, ct), options.RunHttp);
        var portsStage = StageAsync("TCP port scan", ct,
            () => _ports.ScanAsync(options.Target, null, Math.Max(options.PingTimeoutMs, 1000), 16, ct), options.RunPorts);
        await Task.WhenAll(pingStage, dnsStage, httpStage, portsStage);

        if (pingStage.Result.Value is { } pingList)
        {
            pings.AddRange(pingList);
            foreach (var p in pingList) await _writer.SavePingAsync(sessionId, p);
        }
        if (dnsStage.Result.Value is { } dnsList)
        {
            dnsResults.AddRange(dnsList);
            foreach (var d in dnsList) await _writer.SaveDnsAsync(sessionId, d);
        }
        if (httpStage.Result.Value is { } probe)
        {
            httpResults.Add(probe);
            await _writer.SaveHttpAsync(sessionId, probe);
            if (options.RunTls)
            {
                var cert = await SafeAsync("TLS certificate", () => CheckTlsForProbe(options.Target, options.HttpTimeoutMs, ct), warnings);
                if (cert is not null && cert.Error is not null) warnings.Add($"TLS certificate: {cert.Error}");
            }
        }
        if (portsStage.Result.Value is { } portList)
        {
            portResults.AddRange(portList);
            await _writer.SavePortsAsync(sessionId, portList);
        }
        AddStageWarning(warnings, "Ping", pingStage.Result.Error);
        AddStageWarning(warnings, "DNS benchmark", dnsStage.Result.Error);
        AddStageWarning(warnings, "HTTP probe", httpStage.Result.Error);
        AddStageWarning(warnings, "TCP port scan", portsStage.Result.Error);

        // Group 2 — traceroute ∥ LAN discovery
        var traceStage = StageAsync("Traceroute", ct,
            () => _trace.TraceAsync(options.Target, options.TraceMaxHops, options.PingTimeoutMs, ct), options.RunTraceroute);
        var lanStage = StageAsync("LAN discovery", ct,
            () => _lan.DiscoverAsync(Math.Min(options.PingTimeoutMs, 800), 32, ct), options.RunLanScan);
        await Task.WhenAll(traceStage, lanStage);
        if (traceStage.Result.Value is { } trace2) { traceroute = trace2; await _writer.SaveTraceAsync(sessionId, trace2); }
        if (lanStage.Result.Value is { } lan2) { lanHosts.AddRange(lan2); await _writer.SaveLanHostsAsync(sessionId, lan2); }
        AddStageWarning(warnings, "Traceroute", traceStage.Result.Error);
        AddStageWarning(warnings, "LAN discovery", lanStage.Result.Error);

        // Group 3 — bandwidth alone (accurate throughput), then path MTU.
        if (options.RunBandwidth)
        {
            bandwidth = await SafeAsync("Bandwidth test", () => _bandwidth.RunAsync(options.BandwidthMb, ct), warnings);
            if (bandwidth is not null) await _writer.SaveBandwidthAsync(sessionId, bandwidth);
        }
        if (options.RunMtu)
        {
            mtu = await SafeAsync("Path MTU", () => _mtu.DiscoverAsync(options.Target, Math.Max(options.PingTimeoutMs, 1000), ct), warnings);
            if (mtu is not null) await _writer.SaveMtuAsync(sessionId, mtu);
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
            warnings.Add($"{label}: {ex.Message}");
            _logger.LogWarning(ex, "Stage '{Label}' failed", label);
            return default;
        }
    }

    /// <summary>Thread-safe stage wrapper for concurrently executed probe groups:
    /// failures are captured as data instead of mutating the shared warnings list.</summary>
    private async Task<Stage<T>> StageAsync<T>(string label, CancellationToken ct, Func<Task<T>> operation, bool enabled)
    {
        if (!enabled) return new Stage<T>(default, null);
        try
        {
            _logger.LogInformation("Stage '{Label}' started", label);
            var result = await operation();
            _logger.LogInformation("Stage '{Label}' completed", label);
            return new Stage<T>(result, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Stage '{Label}' failed", label);
            return new Stage<T>(default, ex.Message);
        }
    }

    private static void AddStageWarning(List<string> warnings, string label, string? error)
    {
        if (!string.IsNullOrEmpty(error)) warnings.Add($"{label}: {error}");
    }

    private sealed record Stage<T>(T? Value, string? Error);
}
