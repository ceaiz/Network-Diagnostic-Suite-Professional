using System.Collections.Concurrent;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Local web dashboard: a small Kestrel server bound to localhost only. It exposes a
/// self-contained HTML page (no external assets, works offline) and JSON endpoints with
/// the live monitoring snapshot, recent events and recent sessions, so the network status
/// can be watched from any browser on the same machine while the app runs in the tray.
/// </summary>
public sealed class WebDashboardService : IAsyncDisposable
{
    private readonly MonitoringEngine _monitor;
    private readonly ISessionStore _sessions;
    private readonly IEventRecorder _events;
    private readonly ISettingsService _settings;
    private readonly ILogger<WebDashboardService> _logger;
    private readonly ConcurrentQueue<NetworkEvent> _recentEvents = new();
    private readonly object _sync = new();
    private WebApplication? _app;
    private MonitorSampleModel? _lastSample;
    private DateTimeOffset? _startedAt;
    private readonly List<MonitorSampleModel> _samples = [];

    public WebDashboardService(MonitoringEngine monitor, ISessionStore sessions, IEventRecorder events,
        ISettingsService settings, ILogger<WebDashboardService>? logger = null)
    {
        _monitor = monitor;
        _sessions = sessions;
        _events = events;
        _settings = settings;
        _logger = logger ?? NullLogger<WebDashboardService>.Instance;
        _monitor.SampleCollected += OnSample;
        _monitor.AlertRaised += OnAlert;
        _monitor.StateChanged += OnStateChanged;
        _events.EventRecorded += OnEventRecorded;
    }

    public bool IsRunning => _app is not null;
    public int Port { get; private set; }
    public string Url => $"http://localhost:{Port}/";

    public async Task StartAsync()
    {
        if (_app is not null) return;
        Port = Math.Clamp(_settings.Current.WebDashboardPort, 1024, 65535);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options => options.ListenLocalhost(Port));
        _app = builder.Build();

        _app.MapGet("/", () => Results.Text(PageHtml(), "text/html; charset=utf-8"));
        _app.MapGet("/api/status", () => Results.Json(StatusPayload()));
        _app.MapGet("/api/samples", () => Results.Json(SamplesPayload()));
        _app.MapGet("/api/events", () => Results.Json(EventsPayload()));
        _app.MapGet("/api/sessions", async () => Results.Json(await SessionsPayloadAsync()));

        lock (_sync) { _samples.Clear(); _lastSample = null; _startedAt = DateTimeOffset.Now; }
        _ = _app.RunAsync();
        _logger.LogInformation("Web dashboard listening on {Url}", Url);
    }

    public async Task StopAsync()
    {
        if (_app is null) return;
        var app = _app;
        _app = null;
        try { await app.StopAsync(TimeSpan.FromSeconds(3)); } catch { }
        try { await app.DisposeAsync(); } catch { }
        _logger.LogInformation("Web dashboard stopped");
    }

    private void OnSample(object? sender, MonitorSampleModel sample)
    {
        lock (_sync)
        {
            _lastSample = sample;
            _samples.Add(sample);
            if (_samples.Count > 300) _samples.RemoveAt(0);
        }
    }

    private void OnAlert(object? sender, NetworkEvent e) => PushEvent(e);

    private void OnEventRecorded(object? sender, NetworkEvent e) => PushEvent(e);

    private void OnStateChanged(object? sender, MonitoringState state) =>
        PushEvent(new NetworkEvent(DateTimeOffset.Now, EventCategory.Monitoring, EventSeverity.Informational,
            "dashboard", $"Monitoring {state}.", "Engine state change", null));

    private void PushEvent(NetworkEvent e)
    {
        _recentEvents.Enqueue(e);
        while (_recentEvents.Count > 50) _recentEvents.TryDequeue(out _);
    }

    private object StatusPayload()
    {
        lock (_sync)
        {
            return new
            {
                app = "Network Diagnostic Suite Professional",
                version = UpdateService.CurrentVersion,
                serverTime = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                monitorState = _monitor.State.ToString(),
                startedAt = _startedAt?.ToString("yyyy-MM-dd HH:mm:ss"),
                sample = _lastSample is null ? null : new
                {
                    time = _lastSample.Timestamp.ToLocalTime().ToString("HH:mm:ss"),
                    gatewayMs = _lastSample.GatewayMs,
                    internetMs = _lastSample.InternetMs,
                    lossPercent = _lastSample.LossPercent,
                    jitterMs = _lastSample.JitterMs,
                    dnsMs = _lastSample.DnsMs,
                    httpMs = _lastSample.HttpMs,
                    internetUp = _lastSample.InternetUp,
                    gatewayUp = _lastSample.GatewayUp,
                    dnsOk = _lastSample.DnsOk,
                    httpOk = _lastSample.HttpOk
                },
                samplesRecorded = _samples.Count
            };
        }
    }

    private object SamplesPayload()
    {
        lock (_sync)
        {
            return new
            {
                latency = _samples.Select(s => s.InternetMs).ToArray(),
                loss = _samples.Select(s => s.LossPercent).ToArray(),
                jitter = _samples.Select(s => s.JitterMs).ToArray(),
                labels = _samples.Select(s => s.Timestamp.ToLocalTime().ToString("HH:mm:ss")).ToArray()
            };
        }
    }

    private object EventsPayload() => new
    {
        events = _recentEvents.Reverse().Select(e => new
        {
            time = e.Timestamp.ToLocalTime().ToString("HH:mm:ss"),
            severity = e.SeverityName,
            category = e.CategoryName,
            message = e.Message
        })
    };

    private async Task<object> SessionsPayloadAsync()
    {
        try
        {
            var list = await _sessions.ListSessionsAsync(new SessionFilter(null, null, null, null, 15));
            return new
            {
                sessions = list.Select(s => new
                {
                    id = s.Id, name = s.Name, type = s.Type,
                    started = s.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                    quality = s.QualityScore, avgLatencyMs = s.AvgLatencyMs, avgLossPercent = s.AvgLossPercent
                })
            };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message, sessions = Array.Empty<object>() };
        }
    }

    internal static string PageHtml() => """
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta http-equiv="refresh" content="0">
        <title>Network Diagnostic Suite — Dashboard</title>
        <style>
          :root { color-scheme: dark; }
          * { box-sizing: border-box; margin: 0; padding: 0; }
          body { font-family: 'Segoe UI', system-ui, sans-serif; background: #10161f; color: #e7eef7; padding: 24px; }
          h1 { font-size: 20px; margin-bottom: 4px; }
          .sub { color: #93a5bc; font-size: 12.5px; margin-bottom: 20px; }
          .grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(170px, 1fr)); gap: 12px; margin-bottom: 20px; }
          .card { background: #172130; border: 1px solid #263449; border-radius: 10px; padding: 14px; }
          .card .label { color: #93a5bc; font-size: 11px; text-transform: uppercase; letter-spacing: .06em; }
          .card .value { font-size: 24px; font-weight: 700; margin-top: 6px; }
          .good { color: #37b26c; } .warn { color: #d9a13b; } .bad { color: #d95757; } .info { color: #5b9bd5; }
          table { width: 100%; border-collapse: collapse; font-size: 13px; }
          th { text-align: left; color: #93a5bc; font-weight: 600; padding: 8px 10px; background: #1b2c41; }
          td { padding: 7px 10px; border-top: 1px solid #223046; }
          .panels { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
          @media (max-width: 900px) { .panels { grid-template-columns: 1fr; } }
          svg { width: 100%; height: 90px; background: #131c29; border-radius: 8px; }
          .muted { color: #93a5bc; font-size: 12px; }
        </style>
        </head>
        <body>
          <h1>Network Diagnostic Suite Professional — Live Dashboard</h1>
          <div class="sub">Local view of the running desktop application. Auto-refreshes every 3 seconds.</div>
          <div class="grid">
            <div class="card"><div class="label">Monitoring</div><div class="value info" id="state">—</div></div>
            <div class="card"><div class="label">Latency</div><div class="value" id="lat">—</div></div>
            <div class="card"><div class="label">Loss</div><div class="value" id="loss">—</div></div>
            <div class="card"><div class="label">Jitter</div><div class="value" id="jit">—</div></div>
            <div class="card"><div class="label">Internet</div><div class="value" id="up">—</div></div>
            <div class="card"><div class="label">Samples</div><div class="value" id="count">—</div></div>
          </div>
          <div class="card" style="margin-bottom:12px">
            <div class="label" style="margin-bottom:8px">Latency — last 300 samples</div>
            <svg id="chart" preserveAspectRatio="none" viewBox="0 0 600 90"></svg>
          </div>
          <div class="panels">
            <div class="card">
              <div class="label" style="margin-bottom:8px">Recent events</div>
              <table><thead><tr><th>Time</th><th>Severity</th><th>Message</th></tr></thead><tbody id="events"></tbody></table>
            </div>
            <div class="card">
              <div class="label" style="margin-bottom:8px">Recent sessions</div>
              <table><thead><tr><th>Session</th><th>Quality</th><th>Latency</th></tr></thead><tbody id="sessions"></tbody></table>
            </div>
          </div>
        <script>
          async function refresh() {
            try {
              const s = await (await fetch('/api/status')).json();
              const el = id => document.getElementById(id);
              el('state').textContent = s.monitorState;
              el('count').textContent = s.samplesRecorded;
              if (s.sample) {
                el('lat').textContent = s.sample.internetMs == null ? '—' : s.sample.internetMs.toFixed(1) + ' ms';
                el('loss').textContent = s.sample.lossPercent == null ? '—' : s.sample.lossPercent.toFixed(1) + ' %';
                el('jit').textContent = s.sample.jitterMs == null ? '—' : s.sample.jitterMs.toFixed(1) + ' ms';
                el('up').textContent = s.sample.internetUp ? 'Up' : 'Down';
                el('up').className = 'value ' + (s.sample.internetUp ? 'good' : 'bad');
              }
              const d = await (await fetch('/api/samples')).json();
              const pts = (d.latency || []).filter(v => v != null);
              if (pts.length > 1) {
                const max = Math.max(...pts), min = Math.min(...pts), span = (max - min) || 1;
                const step = 600 / (pts.length - 1);
                const path = pts.map((v, i) => (i ? 'L' : 'M') + (i * step).toFixed(1) + ',' + (85 - ((v - min) / span) * 78).toFixed(1)).join(' ');
                document.getElementById('chart').innerHTML =
                  '<polyline points="' + path.replace(/[ML]/g, m => m) + '" fill="none" stroke="#3e93dd" stroke-width="1.6"/>';
              }
              const ev = await (await fetch('/api/events')).json();
              document.getElementById('events').innerHTML = (ev.events || []).slice(0, 10).map(e =>
                '<tr><td class="muted">' + e.time + '</td><td class="' + (e.severity === 'Critical' ? 'bad' : e.severity === 'Warning' ? 'warn' : 'info') + '">' + e.severity + '</td><td>' + e.message + '</td></tr>').join('');
              const ses = await (await fetch('/api/sessions')).json();
              document.getElementById('sessions').innerHTML = (ses.sessions || []).map(x =>
                '<tr><td>' + x.name + '</td><td>' + (x.quality ?? '—') + '</td><td>' + (x.avgLatencyMs == null ? '—' : x.avgLatencyMs.toFixed(1) + ' ms') + '</td></tr>').join('');
            } catch (e) { /* server restarting */ }
          }
          refresh(); setInterval(refresh, 3000);
        </script>
        </body>
        </html>
        """;

    public async ValueTask DisposeAsync()
    {
        _monitor.SampleCollected -= OnSample;
        _monitor.AlertRaised -= OnAlert;
        _monitor.StateChanged -= OnStateChanged;
        _events.EventRecorded -= OnEventRecorded;
        await StopAsync();
    }
}
