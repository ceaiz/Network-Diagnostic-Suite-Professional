using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Scoring;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Reporting.Charts;
using NetworkDiagnostic.Reporting.Writers;

namespace NetworkDiagnostic.Reporting;

public sealed record GeneratedReport(string Format, string FilePath);

/// <summary>Builds report documents from session data and renders them through the requested writers.</summary>
public sealed class ReportService
{
    private readonly ISessionStore _sessions;
    private readonly IEventRecorder _events;

    public ReportService(ISessionStore sessions, IEventRecorder events)
    {
        _sessions = sessions;
        _events = events;
    }

    public async Task<IReadOnlyList<GeneratedReport>> GenerateAsync(ReportRequest request, CancellationToken ct = default)
    {
        var document = request.ReportType switch
        {
            "Executive" => await BuildExecutiveAsync(request, ct),
            "Monitoring" => await BuildMonitoringAsync(request, ct),
            "Comparison" => await BuildComparisonAsync(request, ct),
            _ => await BuildTechnicalAsync(request, ct)
        };
        return Render(document, request.OutputDirectory);
    }

    public ReportDocument BuildEmpty(string type, string title)
    {
        var doc = new ReportDocument { ReportType = type, Title = title };
        doc.Sections.Add(new ReportSectionData("No data",
            "The requested session does not exist or contains no measurements.", []));
        return doc;
    }

    public async Task<ReportDocument> BuildTechnicalAsync(ReportRequest request, CancellationToken ct = default)
    {
        var doc = new ReportDocument { ReportType = "Technical", Title = request.Title, Subtitle = "Complete diagnostic measurements" };
        if (request.SessionId is null) return BuildEmpty("Technical", request.Title);
        var detail = await _sessions.GetSessionDetailAsync(request.SessionId.Value);
        if (detail is null) return BuildEmpty("Technical", request.Title);
        FillSessionHeader(doc, detail);
        var sections = request.Sections;
        var input = ToAnalysisInput(detail);

        if (sections.HasFlag(ReportSection.Summary))
        {
            var (score, components) = new QualityScorer().Score(input, new ScoringWeights());
            doc.HeaderFields.Add(("Quality score", $"{score}/100"));
            doc.Sections.Add(new ReportSectionData("Summary", null, [ReportContent.ScoreTable(components)]));
        }
        if (sections.HasFlag(ReportSection.Findings))
            doc.Sections.Add(new ReportSectionData("Analysis findings", "Facts (evidence) and inferences (possible causes) are separated; confidence is indicative.",
                [ReportContent.FindingsTable(new AnalyticsEngine().Analyze(input))]));
        if (sections.HasFlag(ReportSection.Ping) && detail.PingResults.Count > 0)
            doc.Sections.Add(new ReportSectionData("Ping", null, [ReportContent.PingTable(detail.PingResults)]));
        if (sections.HasFlag(ReportSection.Dns) && detail.DnsResults.Count > 0)
            doc.Sections.Add(new ReportSectionData("DNS", null, [ReportContent.DnsTable(detail.DnsResults)]));
        if (sections.HasFlag(ReportSection.Traceroute) && detail.Traceroutes.Count > 0)
            doc.Sections.Add(new ReportSectionData("Traceroute", null, [ReportContent.TraceTable(detail.Traceroutes)]));
        if (sections.HasFlag(ReportSection.HttpTls) && detail.HttpResults.Count > 0)
            doc.Sections.Add(new ReportSectionData("HTTP / HTTPS", null, [ReportContent.HttpTable(detail.HttpResults)]));
        if (sections.HasFlag(ReportSection.Ports) && detail.PortResults.Count > 0)
            doc.Sections.Add(new ReportSectionData("TCP ports", null, [ReportContent.PortsTable(detail.PortResults)]));
        if (sections.HasFlag(ReportSection.Lan) && detail.LanHosts.Count > 0)
            doc.Sections.Add(new ReportSectionData("LAN devices", null, [ReportContent.LanTable(detail.LanHosts)]));
        if (sections.HasFlag(ReportSection.Bandwidth) && detail.Bandwidth is not null)
            doc.Sections.Add(new ReportSectionData("Bandwidth", $"Endpoint {detail.Bandwidth.Endpoint}. Transfer caps are enforced by the application.",
                [new ReportTable("Throughput", ["Direction", "Speed", "Bytes", "Seconds"],
                    [new List<string> { "Download", ReportContent.Mbps(detail.Bandwidth.DownloadMbps), detail.Bandwidth.DownloadBytes.ToString(), $"{detail.Bandwidth.DownloadSeconds:F2}" },
                     new List<string> { "Upload", ReportContent.Mbps(detail.Bandwidth.UploadMbps), detail.Bandwidth.UploadBytes.ToString(), $"{detail.Bandwidth.UploadSeconds:F2}" }])]));
        if (sections.HasFlag(ReportSection.Mtu) && detail.PathMtu is not null)
            doc.Sections.Add(new ReportSectionData("Path MTU", detail.PathMtu.Detail,
                [new ReportTable("Path MTU estimate", ["Target", "Estimated MTU", "Probes", "Result"],
                    [new List<string> { detail.PathMtu.Target, detail.PathMtu.EstimatedMtu?.ToString() ?? "Inconclusive", detail.PathMtu.TestedProbes.ToString(), detail.PathMtu.Success ? "Estimated" : "Inconclusive" }])]));
        if (sections.HasFlag(ReportSection.Inventory) && detail.Inventory is not null)
            doc.Sections.Add(new ReportSectionData("Network inventory", null, [InventoryTable(detail.Inventory)]));
        if (sections.HasFlag(ReportSection.Monitoring) && detail.MonitorSamples.Count > 0)
            doc.Sections.Add(new ReportSectionData("Monitoring", null, [ReportContent.MonitoringTable(detail.MonitorSamples)]));
        if (detail.Events.Count > 0)
            doc.Sections.Add(new ReportSectionData("Events", null, [ReportContent.EventsTable(detail.Events)]));
        if (sections.HasFlag(ReportSection.Charts))
        {
            AddPingCharts(doc, detail);
            AddMonitoringCharts(doc, detail);
            AddHttpChart(doc, detail);
        }
        return doc;
    }

    public async Task<ReportDocument> BuildExecutiveAsync(ReportRequest request, CancellationToken ct = default)
    {
        var doc = new ReportDocument { ReportType = "Executive", Title = request.Title, Subtitle = "High-level status, key issues and recommendations" };
        if (request.SessionId is null) return BuildEmpty("Executive", request.Title);
        var detail = await _sessions.GetSessionDetailAsync(request.SessionId.Value);
        if (detail is null) return BuildEmpty("Executive", request.Title);
        FillSessionHeader(doc, detail);
        var input = ToAnalysisInput(detail);
        var (score, components) = new QualityScorer().Score(input, new ScoringWeights());
        doc.HeaderFields.Add(("Network quality", $"{score}/100"));
        doc.HeaderFields.Add(("Internet (IPv4)", detail.Inventory?.IPv4Internet switch { true => "Reachable", false => "No ICMP reply", null => "Not tested" }));
        doc.HeaderFields.Add(("Default gateway", detail.Inventory?.DefaultGateway ?? "Not detected"));
        doc.Sections.Add(new ReportSectionData("Quality components", null, [ReportContent.ScoreTable(components)]));
        var findings = new AnalyticsEngine().Analyze(input);
        var top = findings.Where(f => f.Severity >= EventSeverity.Warning).Take(5).ToList();
        if (top.Count > 0)
            doc.Sections.Add(new ReportSectionData("Key issues", "Issues ordered by severity.", [ReportContent.FindingsTable(top)]));
        else
            doc.Sections.Add(new ReportSectionData("Key issues", "No measurements crossed the warning thresholds; see the technical report for details.", []));
        doc.Sections.Add(new ReportSectionData("All findings", null, [ReportContent.FindingsTable(findings)]));
        if (sections_enabled(request.Sections, ReportSection.Charts))
        {
            AddPingCharts(doc, detail);
            AddMonitoringCharts(doc, detail);
        }
        return doc;
    }

    public async Task<ReportDocument> BuildMonitoringAsync(ReportRequest request, CancellationToken ct = default)
    {
        var doc = new ReportDocument { ReportType = "Monitoring", Title = request.Title, Subtitle = "Availability, latency history, alerts and recovery events" };
        if (request.SessionId is null) return BuildEmpty("Monitoring", request.Title);
        var detail = await _sessions.GetSessionDetailAsync(request.SessionId.Value);
        if (detail is null) return BuildEmpty("Monitoring", request.Title);
        FillSessionHeader(doc, detail);
        var samples = detail.MonitorSamples;
        if (samples.Count == 0)
        {
            doc.Sections.Add(new ReportSectionData("No monitoring data", "This session contains no monitoring samples.", []));
            return doc;
        }
        var upSamples = samples.Count(s => s.InternetUp);
        var availability = upSamples * 100.0 / samples.Count;
        var outages = CountOutages(samples);
        var latencies = samples.Where(s => s.InternetMs.HasValue).Select(s => s.InternetMs!.Value).ToList();
        doc.HeaderFields.Add(("Samples", samples.Count.ToString()));
        doc.HeaderFields.Add(("Availability", $"{availability:F2}%"));
        doc.HeaderFields.Add(("Outages", outages.ToString()));
        doc.HeaderFields.Add(("Average latency", ReportContent.F(Core.Statistics.Statistics.Average(latencies))));
        doc.Sections.Add(new ReportSectionData("Availability",
            $"{outageDetails(samples)}", []));
        doc.Sections.Add(new ReportSectionData("Alerts and recovery events", null, [ReportContent.EventsTable(detail.Events)]));
        doc.Sections.Add(new ReportSectionData("Sample history", null, [ReportContent.MonitoringTable(samples)]));
        AddMonitoringCharts(doc, detail);
        return doc;
    }

    public async Task<ReportDocument> BuildComparisonAsync(ReportRequest request, CancellationToken ct = default)
    {
        var doc = new ReportDocument { ReportType = "Comparison", Title = request.Title, Subtitle = "Side-by-side statistics for the selected sessions" };
        var sessions = new List<SessionSummary>();
        foreach (var id in request.CompareSessionIds)
        {
            var detail = await _sessions.GetSessionDetailAsync(id);
            if (detail is null) continue;
            sessions.Add(new SessionSummary(detail.Session.Id, detail.Session.Name, detail.Session.Type,
                detail.Session.StartedAt, detail.Session.EndedAt, detail.Session.QualityScore,
                detail.PingResults.Count, detail.DnsResults.Count, detail.Traceroutes.Count, detail.HttpResults.Count,
                detail.Events.Count, detail.MonitorSamples.Count,
                detail.PingResults.Select(p => p.Statistics.AverageMs).Where(v => v.HasValue).Select(v => v!.Value).Cast<double?>().FirstOrDefault(),
                detail.PingResults.Select(p => (double?)p.Statistics.PacketLossPercent).FirstOrDefault()));
        }
        doc.HeaderFields.Add(("Sessions compared", sessions.Count.ToString()));
        if (sessions.Count < 2)
            doc.Sections.Add(new ReportSectionData("Not enough sessions", "Select at least two sessions in History to compare.", []));
        else
            doc.Sections.Add(new ReportSectionData("Comparison", null, [ReportContent.ComparisonTable(sessions)]));
        return doc;
    }

    private static bool sections_enabled(ReportSection enabled, ReportSection flag) => enabled.HasFlag(flag);

    private static void FillSessionHeader(ReportDocument doc, SessionDetail detail)
    {
        doc.HeaderFields.Add(("Session", detail.Session.Name));
        doc.HeaderFields.Add(("Started", detail.Session.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")));
        doc.HeaderFields.Add(("Ended", detail.Session.EndedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "In progress"));
        doc.HeaderFields.Add(("Machine", detail.Inventory is null ? "N/A" : Environment.MachineName));
    }

    private static SessionAnalysisInput ToAnalysisInput(SessionDetail detail) => new(
        detail.PingResults, detail.DnsResults, detail.Traceroutes, detail.HttpResults,
        detail.MonitorSamples, detail.Bandwidth, detail.Inventory, []);

    private static ReportTable InventoryTable(NetworkInventory inventory) => new(
        "Network adapters",
        ["Name", "Type", "Status", "IPv4", "Gateway", "DNS", "MAC", "MTU"],
        inventory.Adapters.Select(a => new List<string>
        {
            a.Name, a.Type, a.Status, string.Join(" ", a.IPv4), string.Join(" ", a.Gateways),
            string.Join(" ", a.DnsServers), a.MacAddress ?? "-", a.Mtu?.ToString() ?? "-"
        }).ToList());

    private static int CountOutages(IReadOnlyList<MonitorSampleModel> samples)
    {
        var outages = 0;
        var inOutage = false;
        foreach (var s in samples)
        {
            if (!s.InternetUp && !inOutage) { outages++; inOutage = true; }
            else if (s.InternetUp) inOutage = false;
        }
        return outages;
    }

    private static string outageDetails(IReadOnlyList<MonitorSampleModel> samples)
    {
        var outages = CountOutages(samples);
        return outages == 0
            ? "No connectivity outage was observed in this monitoring window."
            : $"{outages} outage window(s) detected. Exact times are listed in the events section.";
    }

    private static void AddPingCharts(ReportDocument doc, SessionDetail detail)
    {
        var ping = detail.PingResults.OrderByDescending(p => p.Statistics.Sent).FirstOrDefault();
        if (ping is null || ping.Packets.Count < 2) return;
        var seq = ping.Packets.Where(p => p.RoundTripMs.HasValue).Select(p => p.RoundTripMs!.Value).ToList();
        if (seq.Count >= 2)
            doc.ChartImages.Add(StaticChartRenderer.RenderSeriesPng($"Latency per packet — {ping.Target}", "RTT (ms)",
                [("Latency", seq)]));
        var loss = ping.Packets.Select(p => p.Success ? 0d : 100d).ToList();
        if (loss.Count >= 2)
            doc.ChartImages.Add(StaticChartRenderer.RenderSeriesPng($"Packet loss per packet — {ping.Target}", "Loss (%)",
                [("Loss", loss)]));
    }

    private static void AddMonitoringCharts(ReportDocument doc, SessionDetail detail)
    {
        var samples = detail.MonitorSamples.OrderBy(s => s.Timestamp).ToList();
        if (samples.Count < 2) return;
        var latency = samples.Where(s => s.InternetMs.HasValue).Select(s => s.InternetMs!.Value).ToList();
        if (latency.Count >= 2)
            doc.ChartImages.Add(StaticChartRenderer.RenderSeriesPng("Latency over monitoring time", "Latency (ms)",
                [("Internet", latency)]));
        var loss = samples.Where(s => s.LossPercent.HasValue).Select(s => s.LossPercent!.Value).ToList();
        if (loss.Count >= 2)
            doc.ChartImages.Add(StaticChartRenderer.RenderSeriesPng("Packet loss over monitoring time", "Loss (%)",
                [("Loss", loss)]));
        var quality = samples.Select(s =>
        {
            var synthetic = new PingStatistics("monitor", 1, s.InternetUp ? 1 : 0, s.LossPercent ?? (s.InternetUp ? 0 : 100),
                s.InternetMs, s.InternetMs, s.InternetMs, s.InternetMs, s.JitterMs, null, EndpointFamily.Unknown);
            return new PingResult("monitor", [], synthetic, s.Timestamp);
        }).ToList();
        if (quality.Count >= 2)
        {
            var scores = quality.Select(p =>
                (double)new QualityScorer().Score(new SessionAnalysisInput([p], [], [], [], [], null, null, []), new ScoringWeights()).Score).ToList();
            doc.ChartImages.Add(StaticChartRenderer.RenderSeriesPng("Quality score over monitoring time", "Score (0-100)",
                [("Score", scores)]));
        }
    }

    private static void AddHttpChart(ReportDocument doc, SessionDetail detail)
    {
        if (detail.HttpResults.Count < 2) return;
        doc.ChartImages.Add(StaticChartRenderer.RenderBarsPng("HTTP total response comparison", "Total (ms)",
            detail.HttpResults.Select(h => (ShortHost(h.Url), h.TotalMs)).ToList()));
    }

    private static string ShortHost(string url)
    {
        try { return new Uri(url).Host; } catch (UriFormatException) { return url; }
    }

    public IReadOnlyList<GeneratedReport> Render(ReportDocument document, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var stamp = document.ReportType.ToLowerInvariant();
        var baseName = Sanitize($"{stamp}_report_{document.GeneratedAt:yyyyMMdd_HHmmss}");
        IReportWriter[] writers =
        [
            new CsvReportWriter(), new JsonReportWriter(), new TxtReportWriter(),
            new HtmlReportWriter(), new XlsxReportWriter()
        ];
        var generated = new List<GeneratedReport>();
        foreach (var writer in writers)
        {
            var path = Path.Combine(outputDirectory, $"{baseName}.{writer.Extension}");
            writer.WriteAsync(document, path).GetAwaiter().GetResult();
            generated.Add(new GeneratedReport(writer.Extension, path));
        }
        return generated;
    }

    /// <summary>Renders the document in a single requested format (used by quick-export in the Diagnostics page).</summary>
    public GeneratedReport RenderSingle(ReportDocument document, string outputDirectory, string format)
    {
        Directory.CreateDirectory(outputDirectory);
        var stamp = document.ReportType.ToLowerInvariant();
        var baseName = Sanitize($"{stamp}_report_{document.GeneratedAt:yyyyMMdd_HHmmss}");
        IReportWriter writer = format.ToLowerInvariant() switch
        {
            "json" => new JsonReportWriter(),
            "csv" => new CsvReportWriter(),
            "html" => new HtmlReportWriter(),
            "txt" => new TxtReportWriter(),
            "xlsx" => new XlsxReportWriter(),
            _ => throw new ArgumentException($"Unsupported export format '{format}'.")
        };
        var path = Path.Combine(outputDirectory, $"{baseName}.{writer.Extension}");
        writer.WriteAsync(document, path).GetAwaiter().GetResult();
        return new GeneratedReport(writer.Extension, path);
    }

    /// <summary>Convenience: build a technical report for a finished diagnostic run and export it in one format.</summary>
    public async Task<GeneratedReport> ExportSessionAsync(long sessionId, string format, string outputDirectory, CancellationToken ct = default)
    {
        var request = new ReportRequest("Technical", $"Technical network report — session {sessionId}",
            ReportSection.All, sessionId, [], outputDirectory);
        var document = await BuildTechnicalAsync(request, ct);
        return RenderSingle(document, outputDirectory, format);
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return string.Join("", name.Split(invalid, StringSplitOptions.RemoveEmptyEntries));
    }
}
