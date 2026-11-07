namespace NetworkDiagnostic.Domain.Models;

public sealed record DiagnosticSession(
    long Id, string Name, string Type, DateTimeOffset StartedAt, DateTimeOffset? EndedAt,
    string? Notes, int? QualityScore);

public sealed record SessionSummary(
    long Id, string Name, string Type, DateTimeOffset StartedAt, DateTimeOffset? EndedAt,
    int? QualityScore, int PingCount, int DnsCount, int TraceCount, int HttpCount,
    int EventCount, int SampleCount, double? AvgLatencyMs, double? AvgLossPercent);

public sealed record MonitorSampleModel(
    DateTimeOffset Timestamp, double? GatewayMs, double? InternetMs, double? LossPercent, double? JitterMs,
    double? DnsMs, double? HttpMs, bool GatewayUp, bool InternetUp, bool DnsOk, bool HttpOk);

public sealed record SessionDetail(
    DiagnosticSession Session,
    IReadOnlyList<PingResult> PingResults,
    IReadOnlyList<DnsAnswer> DnsResults,
    IReadOnlyList<TracerouteResult> Traceroutes,
    IReadOnlyList<HttpProbeResultModel> HttpResults,
    IReadOnlyList<PortCheckResult> PortResults,
    IReadOnlyList<LanHost> LanHosts,
    BandwidthResultModel? Bandwidth,
    PathMtuResultModel? PathMtu,
    IReadOnlyList<MonitorSampleModel> MonitorSamples,
    IReadOnlyList<NetworkEvent> Events,
    NetworkInventory? Inventory);

[Flags]
public enum ReportSection
{
    None = 0,
    Summary = 1,
    Findings = 2,
    Ping = 4,
    Dns = 8,
    Traceroute = 16,
    HttpTls = 32,
    Ports = 64,
    Lan = 128,
    Bandwidth = 256,
    Mtu = 512,
    Charts = 1024,
    Inventory = 2048,
    Monitoring = 4096,
    Comparison = 8192,
    All = Summary | Findings | Ping | Dns | Traceroute | HttpTls | Ports | Lan | Bandwidth | Mtu | Charts | Inventory | Monitoring
}

public sealed record ReportRequest(
    string ReportType, string Title, ReportSection Sections,
    long? SessionId, IReadOnlyList<long> CompareSessionIds, string OutputDirectory);
