using System.Text;
using Microsoft.Extensions.Logging;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Reporting;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Sends the weekly uptime report email (v1.9.0). A 60-second tick checks the
/// pure <see cref="WeeklyReportPlanner"/>; when due, it merges the last
/// 7 days of monitoring samples across all stored monitor sessions, computes
/// the uptime summary and emails it through the SMTP channel. The week's key
/// is persisted after the attempt — success or failure — so a broken SMTP
/// server never causes a retry storm; the next week reports afresh. All
/// faults are logged and swallowed, like the scheduled-diagnostics service.
/// </summary>
public sealed class WeeklyReportService : IDisposable
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(60);

    private readonly ISessionStore _sessions;
    private readonly INotificationService _notifications;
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

    public WeeklyReportService(ISessionStore sessions, INotificationService notifications,
        ISettingsService settings, ILogger<WeeklyReportService> logger)
    {
        _sessions = sessions; _notifications = notifications; _settings = settings; _logger = logger;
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
            var subject = $"Weekly network uptime report — {uptime.InternetAvailabilityPercent:F2}% availability";
            var body = BuildBody(uptime, since, nowLocal);
            var result = await _notifications.SendEmailAsync(subject, body, ct);
            if (result.Success)
                _logger.LogInformation("Weekly uptime report emailed ({Samples} samples).", uptime.SampleCount);
            else
                _logger.LogWarning("Weekly uptime report email failed: {Errors}", string.Join(" ", result.Errors));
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
