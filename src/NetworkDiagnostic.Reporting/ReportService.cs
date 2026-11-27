using System.Globalization;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Scoring;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Reporting.Writers;

namespace NetworkDiagnostic.Reporting;

public sealed record GeneratedReport(string Format, string FilePath);

/// <summary>Builds report documents from session data and renders them through the requested writers.</summary>
public sealed class ReportService
{
    private readonly ISessionStore _sessions;

    public ReportService(ISessionStore sessions)
    {
        _sessions = sessions;
    }

    public async Task<IReadOnlyList<GeneratedReport>> GenerateAsync(ReportRequest request, CancellationToken ct = default)
    {
        var document = request.ReportType switch
        {
            "Executive" => await BuildExecutiveAsync(request, ct),
            "Monitoring" => await BuildMonitoringAsync(request, ct),
            "Comparison" => await BuildComparisonAsync(request, ct),
            "Uptime" => await BuildUptimeAsync(request, ct),
            _ => await BuildTechnicalAsync(request, ct)
        };
        return await RenderAsync(document, request.OutputDirectory, ct);
    }

    public static ReportDocument BuildEmpty(string type, string title)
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
                    [new List<string> { "Download", ReportContent.Mbps(detail.Bandwidth.DownloadMbps), detail.Bandwidth.DownloadBytes.ToString(CultureInfo.InvariantCulture), $"{detail.Bandwidth.DownloadSeconds:F2}" },
                     new List<string> { "Upload", ReportContent.Mbps(detail.Bandwidth.UploadMbps), detail.Bandwidth.UploadBytes.ToString(CultureInfo.InvariantCulture), $"{detail.Bandwidth.UploadSeconds:F2}" }])]));
        if (sections.HasFlag(ReportSection.Mtu) && detail.PathMtu is not null)
            doc.Sections.Add(new ReportSectionData("Path MTU", detail.PathMtu.Detail,
                [new ReportTable("Path MTU estimate", ["Target", "Estimated MTU", "Probes", "Result"],
                    [new List<string> { detail.PathMtu.Target, detail.PathMtu.EstimatedMtu?.ToString(CultureInfo.InvariantCulture) ?? "Inconclusive", detail.PathMtu.TestedProbes.ToString(CultureInfo.InvariantCulture), detail.PathMtu.Success ? "Estimated" : "Inconclusive" }])]));
        if (sections.HasFlag(ReportSection.Inventory) && detail.Inventory is not null)
            doc.Sections.Add(new ReportSectionData("Network inventory", null, [InventoryTable(detail.Inventory)]));
        if (sections.HasFlag(ReportSection.Monitoring) && detail.MonitorSamples.Count > 0)
            doc.Sections.Add(new ReportSectionData("Monitoring", null, [ReportContent.MonitoringTable(detail.MonitorSamples)]));
        if (detail.Events.Count > 0)
            doc.Sections.Add(new ReportSectionData("Events", null, [ReportContent.EventsTable(detail.Events)]));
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
        doc.HeaderFields.Add(("Samples", samples.Count.ToString(CultureInfo.InvariantCulture)));
        doc.HeaderFields.Add(("Availability", $"{availability:F2}%"));
        doc.HeaderFields.Add(("Outages", outages.ToString(CultureInfo.InvariantCulture)));
        doc.HeaderFields.Add(("Average latency", ReportContent.F(Core.Statistics.Statistics.Average(latencies))));
        doc.Sections.Add(new ReportSectionData("Availability",
            $"{outageDetails(samples)}", []));
        doc.Sections.Add(new ReportSectionData("Alerts and recovery events", null, [ReportContent.EventsTable(detail.Events)]));
        doc.Sections.Add(new ReportSectionData("Sample history", null, [ReportContent.MonitoringTable(samples)]));
        return doc;
    }

    /// <summary>
    /// Uptime report (v1.9.0): merges the samples of every stored monitoring
    /// session and summarizes availability per probe, outages and averages.
    /// Unlike the other report types it is not tied to one selected session.
    /// </summary>
    public async Task<ReportDocument> BuildUptimeAsync(ReportRequest request, CancellationToken ct = default)
    {
        var doc = new ReportDocument { ReportType = "Uptime", Title = request.Title, Subtitle = "Availability across all stored monitoring sessions" };
        var monitorSessions = await _sessions.ListSessionsAsync(new SessionFilter(null, "monitor", null, null, 200));
        var samples = new List<MonitorSampleModel>();
        var sessionsUsed = 0;
        foreach (var summary in monitorSessions)
        {
            var detail = await _sessions.GetSessionDetailAsync(summary.Id);
            if (detail is null || detail.MonitorSamples.Count == 0) continue;
            sessionsUsed++;
            samples.AddRange(detail.MonitorSamples);
        }
        var uptime = UptimeCalculator.Compute(samples);
        doc.HeaderFields.Add(("Monitoring sessions", sessionsUsed.ToString(CultureInfo.InvariantCulture)));
        doc.HeaderFields.Add(("Samples", uptime.SampleCount.ToString(CultureInfo.InvariantCulture)));
        if (uptime.FirstSample is { } first && uptime.LastSample is { } last)
            doc.HeaderFields.Add(("Covered period",
                $"{first.ToLocalTime():yyyy-MM-dd HH:mm} to {last.ToLocalTime():yyyy-MM-dd HH:mm}"));
        if (uptime.SampleCount == 0)
        {
            doc.Sections.Add(new ReportSectionData("No monitoring data",
                "No monitoring sessions with samples are stored yet. Run monitoring first, then generate this report.", []));
            return doc;
        }
        doc.HeaderFields.Add(("Internet availability", $"{uptime.InternetAvailabilityPercent:F2}%"));
        doc.HeaderFields.Add(("Outages", uptime.OutageCount.ToString(CultureInfo.InvariantCulture)));
        doc.HeaderFields.Add(("Longest outage", uptime.LongestOutage.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)));
        var table = new ReportTable("Availability by probe",
            ["Probe", "Availability"],
            [
                new List<string> { "Internet", $"{uptime.InternetAvailabilityPercent:F2}%" },
                new List<string> { "Gateway", $"{uptime.GatewayAvailabilityPercent:F2}%" },
                new List<string> { "DNS", $"{uptime.DnsAvailabilityPercent:F2}%" },
                new List<string> { "HTTP response (HEAD)", $"{uptime.HttpAvailabilityPercent:F2}%" },
                new List<string> { "Average latency", uptime.AverageLatencyMs is { } l ? $"{l:F1} ms" : "n/a" },
                new List<string> { "Average packet loss", uptime.AverageLossPercent is { } p ? $"{p:F2}%" : "n/a" }
            ]);
        doc.Sections.Add(new ReportSectionData("Availability", null, [table]));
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
        doc.HeaderFields.Add(("Sessions compared", sessions.Count.ToString(CultureInfo.InvariantCulture)));
        if (sessions.Count < 2)
            doc.Sections.Add(new ReportSectionData("Not enough sessions", "Select at least two sessions in History to compare.", []));
        else
            doc.Sections.Add(new ReportSectionData("Comparison", null, [ReportContent.ComparisonTable(sessions)]));
        return doc;
    }

    private static void FillSessionHeader(ReportDocument doc, SessionDetail detail)
    {
        doc.HeaderFields.Add(("Session", detail.Session.Name));
        doc.HeaderFields.Add(("Started", detail.Session.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
        doc.HeaderFields.Add(("Ended", detail.Session.EndedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "In progress"));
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
            string.Join(" ", a.DnsServers), a.MacAddress ?? "-", a.Mtu?.ToString(CultureInfo.InvariantCulture) ?? "-"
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

    /// <summary>Renders a built document through every writer.
    /// v2.9.0 (Part C, finding 7): this used to block on
    /// <c>GetAwaiter().GetResult()</c> per writer — sync-over-async on
    /// the caller's thread (the UI thread for the Reports page), so a
    /// large report froze the app for the whole render and the caller's
    /// cancellation token was ignored end to end. The writers are now
    /// awaited and the token is honoured between writers.</summary>
    public static async Task<IReadOnlyList<GeneratedReport>> RenderAsync(
        ReportDocument document, string outputDirectory, CancellationToken ct = default)
    {
        Directory.CreateDirectory(outputDirectory);
        var stamp = document.ReportType.ToLowerInvariant();
        var baseName = Sanitize($"{stamp}_report_{document.GeneratedAt:yyyyMMdd_HHmmss}");
        IReportWriter[] writers =
        [
            new JsonReportWriter(), new TxtReportWriter(), new HtmlReportWriter(), new XlsxReportWriter(), new PdfReportWriter()
        ];
        var generated = new List<GeneratedReport>();
        foreach (var writer in writers)
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.Combine(outputDirectory, $"{baseName}.{writer.Extension}");
            await writer.WriteAsync(document, path);
            generated.Add(new GeneratedReport(writer.Extension, path));
        }
        return generated;
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return string.Join("", name.Split(invalid, StringSplitOptions.RemoveEmptyEntries));
    }
}
