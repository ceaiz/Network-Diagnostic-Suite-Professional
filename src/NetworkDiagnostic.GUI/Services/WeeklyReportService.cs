using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Extensions.Logging;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Reporting;
using NetworkDiagnostic.Reporting.Writers;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Generates the weekly uptime report (v1.9.0). A 60-second tick checks the
/// pure <see cref="WeeklyReportPlanner"/>; when due, it merges the last
/// 7 days of monitoring samples across all stored monitor sessions, computes
/// the uptime summary and builds the report body. v2.6.0 (Phase 3, item 6):
/// the report is rendered as a PDF via the Reporting project's
/// <see cref="PdfReportWriter"/> and saved to the user-chosen folder
/// (WeeklyReportSettings.OutputFolder, falling back to the app report
/// directory). It is saved locally only — never sent anywhere. The week's
/// key is persisted after the attempt — success or failure — so a failure
/// never causes a retry storm; the next week reports afresh. All faults are
/// logged and swallowed, like the scheduled-diagnostics service.
/// </summary>
public sealed class WeeklyReportService : IDisposable
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(60);

    private readonly ISessionStore _sessions;
    private readonly ISettingsService _settings;
    private readonly ILogger<WeeklyReportService> _logger;
    private CancellationTokenSource? _cts;

    // v2.4.0 (Phase 0, CA1001): owns the loop CTS. DI singleton — the
    // container disposes it at shutdown, after ExitCleanup has stopped the
    // loop; cancelling here is the belt-and-braces path.
    public void Dispose()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _cts?.Dispose(); } catch (ObjectDisposedException) { }
        _cts = null;
    }
    private Task? _loop;

    public WeeklyReportService(ISessionStore sessions,
        ISettingsService settings, ILogger<WeeklyReportService> logger)
    {
        _sessions = sessions; _settings = settings; _logger = logger;
    }

    public void Start()
    {
        if (_loop is { IsCompleted: false }) return;
        _cts = new CancellationTokenSource();
        _loop = RunLoopAsync(_cts.Token);
    }

    public async Task StopAsync()
    {
        var cts = _cts; var loop = _loop;
        _cts = null; _loop = null;
        if (cts is null) return;
        cts.Cancel();
        if (loop is not null)
        {
            try { await loop.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (Exception) { /* shutdown path */ }
        }
        cts.Dispose();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await TickAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _logger.LogWarning(ex, "Weekly report tick failed."); }
            try { await Task.Delay(TickInterval, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        var settings = _settings.Current;
        var weekly = settings.WeeklyReport ?? new WeeklyReportSettings();
        var nowLocal = DateTimeOffset.Now;
        if (!WeeklyReportPlanner.IsDue(weekly, nowLocal)) return;

        try
        {
            var since = nowLocal.AddDays(-7);
            var monitorSessions = await _sessions.ListSessionsAsync(new SessionFilter(null, "monitor", since, null, 200));
            var samples = new List<MonitorSampleModel>();
            foreach (var summary in monitorSessions)
            {
                var detail = await _sessions.GetSessionDetailAsync(summary.Id);
                if (detail is null) continue;
                samples.AddRange(detail.MonitorSamples.Where(s => s.Timestamp >= since));
            }
            var uptime = UptimeCalculator.Compute(samples);
            var subject = string.Create(CultureInfo.InvariantCulture,
                $"Weekly network uptime report — {uptime.InternetAvailabilityPercent:F2}% availability");
            var body = BuildBody(uptime, since, nowLocal);
            var document = BuildDocument(uptime, body, monitorSessions, since, nowLocal);
            var folder = ResolveOutputFolder(weekly, settings);
            Directory.CreateDirectory(folder);
            var fileName = string.Create(CultureInfo.InvariantCulture,
                $"weekly-report-{nowLocal:yyyy-MM-dd}.pdf");
            var path = Path.Combine(folder, fileName);
            await new PdfReportWriter().WriteAsync(document, path);
            _logger.LogInformation(
                "Weekly uptime report saved locally to {Path} ({Samples} samples): {Subject}",
                path, uptime.SampleCount, subject);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Weekly uptime report failed.");
        }
        finally
        {
            // Record the attempt for this week even on failure (same policy as
            // scheduled diagnostics): no retry storm, next week tries afresh.
            try
            {
                var current = _settings.Current;
                (current.WeeklyReport ??= new WeeklyReportSettings()).LastSentWeekKey =
                    WeeklyReportPlanner.WeekKey(DateTimeOffset.Now);
                _settings.Save(current);
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not persist the weekly report state."); }
        }
    }

    /// <summary>Builds the PDF document from the same computed data as the
    /// text body: uptime summary plus the recent monitor sessions table.</summary>
    internal static ReportDocument BuildDocument(UptimeSummary uptime, string body,
        IReadOnlyList<SessionSummary> sessions, DateTimeOffset since, DateTimeOffset now)
    {
        var document = new ReportDocument
        {
            ReportType = "Weekly uptime",
            Title = "Weekly network uptime report",
            Subtitle = string.Create(CultureInfo.InvariantCulture,
                $"Period: {since:yyyy-MM-dd HH:mm} to {now:yyyy-MM-dd HH:mm} (last 7 days)"),
            GeneratedAt = now
        };
        document.HeaderFields.Add(("Internet availability",
            string.Create(CultureInfo.InvariantCulture, $"{uptime.InternetAvailabilityPercent:F2}%")));
        document.HeaderFields.Add(("Samples", uptime.SampleCount.ToString(CultureInfo.InvariantCulture)));
        document.HeaderFields.Add(("Outages", uptime.OutageCount.ToString(CultureInfo.InvariantCulture)));
        var rows = sessions.Select(s => (IReadOnlyList<string>)
            [
                s.Name,
                s.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                s.SampleCount.ToString(CultureInfo.InvariantCulture),
                s.EventCount.ToString(CultureInfo.InvariantCulture)
            ]).ToList();
        document.Sections.Add(new ReportSectionData("Uptime summary", body,
            [new ReportTable("Recent monitor sessions",
                ["Session", "Started", "Samples", "Events"], rows)]));
        return document;
    }

    internal static string ResolveOutputFolder(WeeklyReportSettings weekly, AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(weekly.OutputFolder)) return weekly.OutputFolder;
        return OutputPaths.ExportsRoot(settings.ReportDirectory);
    }

    private static string BuildBody(UptimeSummary uptime, DateTimeOffset since, DateTimeOffset now)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Network Diagnostic Suite Professional — weekly uptime report");
        sb.AppendLine(string.Create(CultureInfo.CurrentCulture, $"Period: {since:yyyy-MM-dd HH:mm} to {now:yyyy-MM-dd HH:mm} (last 7 days)"));
        sb.AppendLine();
        if (uptime.SampleCount == 0)
        {
            sb.AppendLine("No monitoring samples were recorded in this period.");
            return sb.ToString();
        }
        sb.AppendLine(string.Create(CultureInfo.CurrentCulture, $"Samples: {uptime.SampleCount}"));
        sb.AppendLine(string.Create(CultureInfo.CurrentCulture, $"Internet availability: {uptime.InternetAvailabilityPercent:F2}%"));
        sb.AppendLine(string.Create(CultureInfo.CurrentCulture, $"Gateway availability:  {uptime.GatewayAvailabilityPercent:F2}%"));
        sb.AppendLine(string.Create(CultureInfo.CurrentCulture, $"DNS availability:      {uptime.DnsAvailabilityPercent:F2}%"));
        sb.AppendLine(string.Create(CultureInfo.CurrentCulture, $"HTTP response (HEAD) availability: {uptime.HttpAvailabilityPercent:F2}%"));
        sb.AppendLine(string.Create(CultureInfo.CurrentCulture, $"Average latency:       {(uptime.AverageLatencyMs is { } l ? $"{l:F1} ms" : "n/a")}"));
        sb.AppendLine(string.Create(CultureInfo.CurrentCulture, $"Average packet loss:   {(uptime.AverageLossPercent is { } p ? $"{p:F2}%" : "n/a")}"));
        sb.AppendLine(string.Create(CultureInfo.CurrentCulture, $"Outages: {uptime.OutageCount} (longest {uptime.LongestOutage:hh\\:mm\\:ss})"));
        return sb.ToString();
    }
}
