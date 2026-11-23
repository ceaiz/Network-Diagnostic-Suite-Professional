using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Local web dashboard (v1.2.0): a small read-only HTTP server bound to 127.0.0.1 that shows
/// the live monitoring state and stored sessions in any browser. Never exposed to the network.
/// </summary>
public sealed class LocalDashboardService : IDisposable
{
    private readonly ISessionStore _sessions;
    private readonly MonitoringEngine _monitor;
    private readonly ISettingsService _settings;
    private readonly UiNotifier _notifier;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private MonitorSampleModel? _lastSample;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public LocalDashboardService(ISessionStore sessions, MonitoringEngine monitor, ISettingsService settings, UiNotifier notifier)
    {
        _sessions = sessions;
        _monitor = monitor;
        _settings = settings;
        _notifier = notifier;
        _monitor.SampleCollected += (_, s) => _lastSample = s;
    }

    public bool IsRunning => _listener is not null;
    public int Port => Math.Clamp(_settings.Current.DashboardPort, 1024, 65535);
    public string Url => $"http://localhost:{Port}/";

    public bool Start()
    {
        if (IsRunning) return true;
        try
        {
            var listener = new HttpListener();
            listener.Prefixes.Add(Url);
            listener.Start();
            _listener = listener;
            _cts = new CancellationTokenSource();
            _ = AcceptLoopAsync(_cts.Token);
            _notifier.SetStatus($"Local dashboard running at {Url}");
            return true;
        }
        catch (Exception ex)
        {
            _listener = null;
            _notifier.ShowToast($"Dashboard could not start on port {Port}: {ex.Message}", "Warning");
            return false;
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); _listener?.Stop(); _listener?.Close(); } catch (Exception) { }
        _listener = null;
        // v2.4.0 (Phase 0): the CTS was previously dropped undisposed on every stop.
        try { _cts?.Dispose(); } catch (ObjectDisposedException) { }
        _cts = null;
        _notifier.SetStatus("Local dashboard stopped.");
    }

    // v2.4.0 (Phase 0, CA1001): owns a CTS and an HttpListener. DI singleton —
    // the container disposes it at shutdown; teardown here is silent (no
    // notifier calls during container disposal).
    public void Dispose()
    {
        try { _cts?.Cancel(); _listener?.Stop(); _listener?.Close(); } catch (Exception) { }
        _listener = null;
        try { _cts?.Dispose(); } catch (ObjectDisposedException) { }
        _cts = null;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().WaitAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (Exception) { break; }
            _ = Task.Run(() => SafeHandle(ctx), CancellationToken.None);
        }
    }

    private async Task SafeHandle(HttpListenerContext ctx)
    {
        try
        {
            var path = ctx.Request.Url?.AbsolutePath ?? "/";
            switch (path)
            {
                case "/" or "/index.html":
                    await WriteAsync(ctx, 200, "text/html; charset=utf-8", DashboardHtml);
                    break;
                case "/api/status":
                    await WriteJsonAsync(ctx, StatusPayload());
                    break;
                case "/api/sessions":
                    var list = await _sessions.ListSessionsAsync(new SessionFilter(null, null, null, null, 50));
                    await WriteJsonAsync(ctx, list);
                    break;
                case var p when p.StartsWith("/api/session/", StringComparison.Ordinal):
                    var idPart = p["/api/session/".Length..];
                    if (long.TryParse(idPart, out var id))
                    {
                        var detail = await _sessions.GetSessionDetailAsync(id);
                        if (detail is null) await WriteAsync(ctx, 404, "text/plain", "Not found");
                        else await WriteJsonAsync(ctx, detail);
                    }
                    else await WriteAsync(ctx, 400, "text/plain", "Bad session id");
                    break;
                default:
                    await WriteAsync(ctx, 404, "text/plain", "Not found");
                    break;
            }
        }
        catch (Exception) { /* a broken browser tab must not kill the dashboard loop */ }
    }

    private object StatusPayload() => new
    {
        app = "Network Diagnostic Suite Professional",
        version = typeof(LocalDashboardService).Assembly.GetName().Version?.ToString(3),
        monitoring = _monitor.State.ToString(),
        lastSample = _lastSample is null ? null : new
        {
            time = _lastSample.Timestamp.ToLocalTime(),
            gatewayMs = _lastSample.GatewayMs,
            internetMs = _lastSample.InternetMs,
            lossPercent = _lastSample.LossPercent,
            jitterMs = _lastSample.JitterMs,
            gatewayUp = _lastSample.GatewayUp,
            internetUp = _lastSample.InternetUp
        }
    };

    private static async Task WriteAsync(HttpListenerContext ctx, int status, string contentType, string body)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = contentType;
        var bytes = Encoding.UTF8.GetBytes(body);
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes);
        ctx.Response.Close();
    }

    private static Task WriteJsonAsync(HttpListenerContext ctx, object payload) =>
        WriteAsync(ctx, 200, "application/json; charset=utf-8", JsonSerializer.Serialize(payload, Json));

    private const string DashboardHtml = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>Network Diagnostic Suite — Dashboard</title>
<meta name="viewport" content="width=device-width, initial-scale=1">
<style>
  :root { color-scheme: dark; }
  body { font-family: 'Segoe UI', system-ui, sans-serif; background:#10161f; color:#e7eef7; margin:0; padding:28px; }
  h1 { font-size:20px; margin:0 0 4px; } .sub { color:#93a5bc; font-size:12.5px; margin-bottom:22px; }
  .grid { display:grid; grid-template-columns:repeat(auto-fit,minmax(170px,1fr)); gap:12px; max-width:1000px; }
  .card { background:#172130; border:1px solid #263449; border-radius:10px; padding:14px; }
  .card h3 { margin:0; font-size:11px; text-transform:uppercase; color:#93a5bc; letter-spacing:.6px; }
  .card p { margin:6px 0 0; font-size:22px; font-weight:600; }
  table { border-collapse:collapse; width:100%; max-width:1000px; margin-top:24px; font-size:13px; }
  th { text-align:left; background:#1b2c41; padding:8px 10px; color:#e7eef7; }
  td { padding:7px 10px; border-bottom:1px solid #223046; }
  .ok { color:#37b26c; } .bad { color:#d95757; } a { color:#5ca9ec; text-decoration:none; }
</style>
</head>
<body>
<h1>Network Diagnostic Suite Professional</h1>
<div class="sub">Read-only local dashboard · bound to 127.0.0.1 only · auto-refreshes every 5 s</div>
<div class="grid" id="cards"></div>
<table id="sessions">
  <thead><tr><th>#</th><th>Session</th><th>Type</th><th>Started</th><th>Quality</th><th>Latency</th><th>Loss</th><th></th></tr></thead>
  <tbody></tbody>
</table>
<script>
const fmt = v => v == null ? '—' : v;
async function refresh() {
  try {
    const s = await (await fetch('/api/status')).json();
    const ls = s.lastSample;
    const cards = [
      ['App version', s.version || '—'],
      ['Monitoring', s.monitoring],
      ['Internet latency', ls ? fmt(ls.internetMs != null ? ls.internetMs.toFixed(1) + ' ms' : null) : '—'],
      ['Packet loss', ls && ls.lossPercent != null ? ls.lossPercent.toFixed(1) + ' %' : '—'],
      ['Gateway', ls ? (ls.gatewayUp ? '<span class="ok">up</span>' : '<span class="bad">down</span>') : '—'],
      ['Internet', ls ? (ls.internetUp ? '<span class="ok">up</span>' : '<span class="bad">down</span>') : '—'],
    ];
    document.getElementById('cards').innerHTML = cards.map(c => `<div class="card"><h3>${c[0]}</h3><p>${c[1]}</p></div>`).join('');
    const list = await (await fetch('/api/sessions')).json();
    document.querySelector('#sessions tbody').innerHTML = list.map(r =>
      `<tr><td>${r.id}</td><td>${r.name}</td><td>${r.type}</td><td>${new Date(r.startedAt).toLocaleString()}</td>` +
      `<td>${fmt(r.qualityScore)}</td><td>${r.avgLatencyMs != null ? r.avgLatencyMs.toFixed(1) + ' ms' : '—'}</td>` +
      `<td>${r.avgLossPercent != null ? r.avgLossPercent.toFixed(1) + ' %' : '—'}</td>` +
      `<td><a href="#" onclick="openSession(${r.id});return false;">details</a></td></tr>`).join('');
  } catch (e) { /* dashboard tab keeps retrying */ }
}
async function openSession(id) {
  const d = await (await fetch('/api/session/' + id)).json();
  alert(JSON.stringify({session: d.session, pings: d.pingResults.length, dns: d.dnsResults.length,
    traces: d.traceroutes.length, samples: d.monitorSamples.length, events: d.events.length}, null, 2));
}
refresh(); setInterval(refresh, 5000);
</script>
</body>
</html>
""";
}
