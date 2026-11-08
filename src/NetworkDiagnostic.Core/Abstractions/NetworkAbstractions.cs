using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Core.Abstractions;

public interface IPingService
{
    Task<PingResult> PingAsync(string target, int count, int timeoutMs, int intervalMs, CancellationToken ct = default);
    Task<PingResult> PingOnceAsync(string target, int timeoutMs, CancellationToken ct = default);
    IAsyncEnumerable<PingResult> PingContinuousAsync(string target, int timeoutMs, int intervalMs, CancellationToken ct);
    Task<bool> IsReachableAsync(string target, int timeoutMs, CancellationToken ct = default);
}

public interface IDnsService
{
    Task<DnsAnswer> QueryAsync(string name, string recordType, string? resolver, int timeoutMs, CancellationToken ct = default, bool useCache = true);
    Task<IReadOnlyList<DnsAnswer>> BenchmarkAsync(string name, IReadOnlyList<string> resolvers, int timeoutMs, CancellationToken ct = default);
    Task<string?> ReverseLookupAsync(System.Net.IPAddress address, CancellationToken ct = default);
}

public interface ITracerouteService
{
    Task<TracerouteResult> TraceAsync(string target, int maxHops, int timeoutMs, CancellationToken ct = default);
}

public interface ITcpPortService
{
    Task<PortCheckResult> CheckAsync(string host, int port, int timeoutMs, CancellationToken ct = default);
    Task<IReadOnlyList<PortCheckResult>> ScanAsync(string host, IEnumerable<int>? ports, int timeoutMs, int concurrency, CancellationToken ct = default);
}

public interface IHttpProbeService
{
    Task<HttpProbeResultModel> ProbeAsync(string target, int timeoutMs, CancellationToken ct = default);
    Task<TlsCertificateInfo> CheckCertificateAsync(string host, int port, int timeoutMs, CancellationToken ct = default);
}

public sealed record TlsCertificateInfo(
    string Host, bool Success, string? Subject, string? Issuer, DateTimeOffset? NotBefore,
    DateTimeOffset? NotAfter, int? DaysRemaining, string? TlsVersion, IReadOnlyList<string> ChainSubjects, string? Error);

public interface ILanDiscoveryService
{
    Task<IReadOnlyList<LanHost>> DiscoverAsync(int timeoutMs, int concurrency, CancellationToken ct = default);
}

public interface IBandwidthTestService
{
    Task<BandwidthResultModel> RunAsync(int megabytesPerDirection, CancellationToken ct = default);
}

public interface IPathMtuService
{
    Task<PathMtuResultModel> DiscoverAsync(string target, int timeoutMs, CancellationToken ct = default);
}

public interface INetworkInventoryService
{
    NetworkInventory CollectLocal(bool includeWifi);
    Task<NetworkInventory> CollectAsync(bool includeWifi, bool resolvePublicIp, CancellationToken ct = default);
    string? GetDefaultGateway();
}

public interface IAnalyticsEngine
{
    IReadOnlyList<Finding> Analyze(SessionAnalysisInput input);
}
