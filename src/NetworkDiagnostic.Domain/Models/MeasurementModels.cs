namespace NetworkDiagnostic.Domain.Models;

public enum EndpointFamily { IPv4, IPv6, Unknown }

public sealed record PingPacket(int Sequence, bool Success, double? RoundTripMs, string? Address, string Status, DateTimeOffset Timestamp);

public sealed record PingStatistics(
    string Target, int Sent, int Received, double PacketLossPercent,
    double? MinMs, double? MaxMs, double? AverageMs, double? MedianMs,
    double? JitterMs, double? StandardDeviationMs, EndpointFamily Family)
{
    public static PingStatistics Empty(string target) => new(target, 0, 0, 100, null, null, null, null, null, null, EndpointFamily.Unknown);
}

public sealed record PingResult(string Target, IReadOnlyList<PingPacket> Packets, PingStatistics Statistics, DateTimeOffset CreatedAt);

public sealed record DnsAnswer(string Name, string RecordType, string Resolver, bool Success, double ElapsedMs,
    IReadOnlyList<string> Answers, string? Error, DateTimeOffset CreatedAt);

public sealed record TracerouteHopResult(int Hop, string? Address, string? Hostname, double? RttMs, bool TimedOut, string Family);

public sealed record TracerouteResult(string Target, string Family, IReadOnlyList<TracerouteHopResult> Hops, DateTimeOffset CreatedAt);

public enum PortState { Open, Closed, Timeout, Unknown }

public sealed record PortCheckResult(string Host, int Port, PortState State, string Service, double ElapsedMs, string? Error, DateTimeOffset CreatedAt);

public sealed record HttpProbeResultModel(
    string Url, bool Success, double DnsMs, double TcpMs, double TlsMs, double TtfbMs, double TotalMs,
    int? StatusCode, string? ReasonPhrase, long ResponseBytes, string? TlsVersion,
    string? CertificateSubject, string? CertificateIssuer, DateTimeOffset? CertificateExpires,
    IReadOnlyDictionary<string, string> Headers, string? Error, DateTimeOffset CreatedAt);

public sealed record LanHost(string Address, string? Hostname, string? MacAddress, string? Vendor, bool Responded, double? LatencyMs);

public sealed record BandwidthResultModel(double? DownloadMbps, double? UploadMbps, double DownloadSeconds, double UploadSeconds,
    long DownloadBytes, long UploadBytes, double? StabilityPercent, string Endpoint, string? Error, DateTimeOffset CreatedAt);

public sealed record PathMtuResultModel(string Target, int? EstimatedMtu, int TestedProbes, bool Success, string Detail, DateTimeOffset CreatedAt);

public sealed record AdapterInfoModel(string Name, string Description, string Type, string Status, string? MacAddress,
    IReadOnlyList<string> IPv4, IReadOnlyList<string> IPv6, IReadOnlyList<string> Gateways,
    IReadOnlyList<string> DnsServers, IReadOnlyList<string> Netmasks, long? BytesReceived, long? BytesSent, int? Mtu);

public sealed record WiFiInfoModel(string? Ssid, string? Bssid, string? Signal, string? Channel, string? Frequency,
    string? LinkSpeed, string? State, string? Adapter, string? RawOutput);

public sealed record RouteModel(string Destination, string Mask, string Gateway, string Interface, int? Metric);

public sealed record NeighborModel(string Address, string? MacAddress, string? State);

public sealed record NetworkInventory(
    IReadOnlyList<AdapterInfoModel> Adapters, IReadOnlyList<RouteModel> Routes,
    IReadOnlyList<NeighborModel> Neighbors, WiFiInfoModel? WiFi, string? DefaultGateway,
    string? PublicIp, string? PublicIpError, bool? IPv4Internet, bool? IPv6Internet, DateTimeOffset CapturedAt);
