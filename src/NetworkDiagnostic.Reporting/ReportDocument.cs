using System.Globalization;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Reporting;

/// <summary>Format-neutral report document every writer projects.</summary>
public sealed class ReportDocument
{
    public string ReportType { get; init; } = "Technical";
    public string Title { get; init; } = "Network Report";
    public string Subtitle { get; init; } = string.Empty;
    public DateTimeOffset GeneratedAt { get; init; } = DateTimeOffset.Now;
    public List<(string Field, string Value)> HeaderFields { get; } = [];
    public List<ReportSectionData> Sections { get; } = [];
}

public sealed record ReportTable(string Title, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows);

public sealed record ReportSectionData(string Title, string? Summary, IReadOnlyList<ReportTable> Tables);

public interface IReportWriter
{
    string Extension { get; }
    Task WriteAsync(ReportDocument document, string filePath);
}

public static class ReportContent
{
    public static string F(double? v, string unit = "ms") => v.HasValue ? $"{v.Value:F2} {unit}" : "N/A";
    public static string Mbps(double? v) => v.HasValue ? $"{v.Value:F2} Mbps" : "N/A";

    public static ReportTable PingTable(IReadOnlyList<PingResult> pings) => new(
        "Ping statistics",
        ["Target", "Sent", "Received", "Loss %", "Min", "Avg", "Median", "Max", "Jitter", "StdDev"],
        pings.Select(p => new List<string>
        {
            p.Target, p.Statistics.Sent.ToString(CultureInfo.InvariantCulture), p.Statistics.Received.ToString(CultureInfo.InvariantCulture),
            $"{p.Statistics.PacketLossPercent:F1}", F(p.Statistics.MinMs), F(p.Statistics.AverageMs),
            F(p.Statistics.MedianMs), F(p.Statistics.MaxMs), F(p.Statistics.JitterMs), F(p.Statistics.StandardDeviationMs)
        }).ToList());

    public static ReportTable DnsTable(IReadOnlyList<DnsAnswer> dns) => new(
        "DNS results",
        ["Name", "Type", "Resolver", "Success", "Elapsed", "Answers", "Error"],
        dns.Select(d => new List<string>
        {
            d.Name, d.RecordType, d.Resolver, d.Success ? "Yes" : "No", $"{d.ElapsedMs:F1}",
            string.Join("; ", d.Answers), d.Error ?? "-"
        }).ToList());

    public static ReportTable TraceTable(IReadOnlyList<TracerouteResult> traces) => new(
        "Traceroute hops",
        ["Target", "Hop", "Address", "Hostname", "RTT", "Status"],
        traces.SelectMany(t => t.Hops.Select(h => new List<string>
        {
            t.Target, h.Hop.ToString(CultureInfo.InvariantCulture), h.Address ?? "*", h.Hostname ?? "-",
            h.RttMs.HasValue ? $"{h.RttMs:F1}" : "-", h.TimedOut ? "Timeout" : "Reply"
        })).ToList());

    public static ReportTable HttpTable(IReadOnlyList<HttpProbeResultModel> http) => new(
        "HTTP/HTTPS results",
        ["URL", "Status", "DNS", "TCP", "TLS", "TTFB", "Total", "Bytes", "TLS ver", "Error"],
        http.Select(h => new List<string>
        {
            h.Url, h.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? "-", $"{h.DnsMs:F0}", $"{h.TcpMs:F0}", $"{h.TlsMs:F0}",
            $"{h.TtfbMs:F0}", $"{h.TotalMs:F0}", h.ResponseBytes.ToString(CultureInfo.InvariantCulture), h.TlsVersion ?? "-", h.Error ?? "-"
        }).ToList());

    public static ReportTable PortsTable(IReadOnlyList<PortCheckResult> ports) => new(
        "TCP port checks",
        ["Host", "Port", "State", "Service", "Elapsed", "Error"],
        ports.Select(p => new List<string>
        {
            p.Host, p.Port.ToString(CultureInfo.InvariantCulture), p.State.ToString(), p.Service,
            $"{p.ElapsedMs:F1}", p.Error ?? "-"
        }).ToList());

    public static ReportTable LanTable(IReadOnlyList<LanHost> hosts) => new(
        "Discovered LAN devices",
        ["Address", "Hostname", "MAC", "RTT", "Responded"],
        hosts.Select(h => new List<string>
        {
            h.Address, h.Hostname ?? "-", h.MacAddress ?? "-", h.LatencyMs.HasValue ? $"{h.LatencyMs:F1}" : "-",
            h.Responded ? "Yes" : "No"
        }).ToList());

    public static ReportTable MonitoringTable(IReadOnlyList<MonitorSampleModel> samples) => new(
        "Monitoring samples",
        ["Time", "Gateway", "Internet", "Loss %", "Jitter", "DNS", "HTTP response (HEAD)", "Gateway up", "Internet up"],
        samples.Select(s => new List<string>
        {
            s.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), F(s.GatewayMs), F(s.InternetMs),
            F(s.LossPercent, "%"), F(s.JitterMs), F(s.DnsMs), F(s.HttpMs),
            s.GatewayUp ? "Yes" : "No", s.InternetUp ? "Yes" : "No"
        }).ToList());

    public static ReportTable EventsTable(IReadOnlyList<NetworkEvent> events) => new(
        "Network events",
        ["Time", "Category", "Severity", "Target", "Message"],
        events.Select(e => new List<string>
        {
            e.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), e.CategoryName, e.SeverityName,
            e.Target, e.Message
        }).ToList());

    public static ReportTable FindingsTable(IReadOnlyList<Finding> findings) => new(
        "Analysis findings",
        ["Severity", "Finding", "Evidence", "Possible cause", "Confidence", "Recommendation"],
        findings.Select(f => new List<string>
        {
            f.Severity.ToString(), f.Title, f.Evidence, f.PossibleCause,
            $"{f.ConfidencePercent:F0}%", f.Recommendation
        }).ToList());

    public static ReportTable ScoreTable(IReadOnlyList<QualityComponentScore> components) => new(
        "Quality score components",
        ["Component", "Score", "Weight (normalized)", "Formula"],
        components.Select(c => new List<string>
        {
            c.Name, $"{c.Score:F1}", $"{c.NormalizedWeight:P0}", c.Formula
        }).ToList());

    public static ReportTable ComparisonTable(IReadOnlyList<SessionSummary> sessions) => new(
        "Session comparison",
        ["Session", "Type", "Started", "Quality", "Avg latency", "Avg loss %", "Pings", "Events"],
        sessions.Select(s => new List<string>
        {
            s.Name, s.Type, s.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            s.QualityScore?.ToString(CultureInfo.InvariantCulture) ?? "N/A",
            s.AvgLatencyMs.HasValue ? $"{s.AvgLatencyMs:F1}" : "N/A",
            s.AvgLossPercent.HasValue ? $"{s.AvgLossPercent:F1}" : "N/A",
            s.PingCount.ToString(CultureInfo.InvariantCulture), s.EventCount.ToString(CultureInfo.InvariantCulture)
        }).ToList());
}
