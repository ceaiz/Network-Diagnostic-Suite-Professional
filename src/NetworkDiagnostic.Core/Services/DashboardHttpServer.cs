using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace NetworkDiagnostic.Core.Services;

/// <summary>One ad-hoc probe request from POST /api/tools/run (v1.9.0).</summary>
public sealed record DashboardProbeRequest(string Tool, string Target);

/// <summary>Authorization level resolved per dashboard request (v2.1.0).</summary>
public enum DashboardAuthLevel
{
    None,
    ReadOnly,
    Full
}

/// <summary>Immutable configuration for <see cref="DashboardHttpServer"/>.</summary>
public sealed class DashboardServerOptions
{
    public int Port { get; init; } = 8787;
    public bool RequireToken { get; init; } = true;
    public string AccessToken { get; init; } = string.Empty;
    /// <summary>Read-only share token (v2.1.0): requests carrying this token
    /// (query "t" or X-Dashboard-Token header) may use the read routes
    /// (/api/snapshot, /events) but every POST control route
    /// answers 403. Empty = share mode disabled.</summary>
    public string ReadOnlyToken { get; init; } = string.Empty;
    /// <summary>LAN access (v2.1.0): also bind the wildcard prefix so other
    /// devices on the local network can reach the dashboard. Off by default;
    /// on Windows this can require a URL ACL reservation or firewall
    /// allowance — Start() surfaces the listener failure when it is refused.</summary>
    public bool AllowLanAccess { get; init; }
    /// <summary>Use HTTPS prefixes (v2.2.0). Requires an http.sys certificate binding on Windows.</summary>
    public bool UseHttps { get; init; }
    /// <summary>PWA manifest JSON served at /manifest.webmanifest (v2.1.0); null disables the route.</summary>
    public string? WebAppManifest { get; init; }
    /// <summary>Service-worker script served at /sw.js (v2.1.0); null disables the route.</summary>
    public string? ServiceWorkerScript { get; init; }
    /// <summary>PNG icon bytes served at /icon.png (v2.1.0), referenced by the manifest; null disables the route.</summary>
    public byte[]? PwaIconPng { get; init; }
    public string Html { get; init; } = string.Empty;
    public Func<CancellationToken, Task<object?>> SnapshotProvider { get; init; } = _ => Task.FromResult<object?>(null);
    /// <summary>
    /// Optional monitoring-control handlers, supplied by the WPF adapter (WebDashboardService),
    /// which runs the existing MonitoringViewModel start/stop commands on the UI thread.
    /// Each returns (Ok, Error): Ok false produces a 409 with the supplied user-facing error.
    /// When null, POST /api/monitoring/start|stop answers 503 — the endpoints are never
    /// left unauthenticated: they sit behind the same token check as every other /api/* route.
    /// </summary>
    public Func<CancellationToken, Task<(bool Ok, string? Error)>>? StartMonitoring { get; init; }
    public Func<CancellationToken, Task<(bool Ok, string? Error)>>? StopMonitoring { get; init; }
    /// <summary>
    /// Optional quick-probe handler (v1.9.0), supplied by the WPF adapter: runs one
    /// ad-hoc probe (ping / dns / http) for POST /api/tools/run and returns the
    /// result payload to serialize. Same contract as the monitoring handlers:
    /// (false, error) answers 409, a null handler answers 503, and the route sits
    /// behind the same /api/* token check as everything else.
    /// </summary>
    public Func<DashboardProbeRequest, CancellationToken, Task<(bool Ok, string? Error, object? Result)>>? RunProbe { get; init; }
    /// <summary>
    /// Optional payload providers for the v2.8.0 chart-parity endpoints
    /// GET /api/traffic (Live Traffic section data) and
    /// GET /api/multi-targets (persisted per-target latency history + live
    /// status). Same contract as the other optional handlers: behind the
    /// /api/* token check, and a null provider answers 503 — hosts that
    /// cannot supply the data (e.g. the headless Service host) degrade
    /// honestly instead of serving empty charts.
    /// </summary>
    public Func<CancellationToken, Task<object?>>? TrafficProvider { get; init; }
    public Func<CancellationToken, Task<object?>>? MultiTargetProvider { get; init; }
    /// <summary>Optional log sink (keeps this dependency-free class decoupled from ILogger).</summary>
    public Action<string>? Log { get; init; }
}

/// <summary>
/// Framework-free local HTTP + Server-Sent-Events server for the web dashboard.
/// Design rules enforced here:
///  - no socket I/O on the UI thread and never while holding a lock: every SSE client owns a
///    bounded drop-oldest <see cref="Channel{T}"/> plus one dedicated writer task, and
///    <see cref="BroadcastAsync"/> only enqueues;
///  - dead clients are removed by their dictionary key (never by tuple equality);
///  - /api/* and /events require an access token (query string "t" or "X-Dashboard-Token" header)
///    when <see cref="DashboardServerOptions.RequireToken"/> is set — query tokens keep EventSource working;
///  - the monitoring-control endpoints POST /api/monitoring/start and /api/monitoring/stop are
///    covered by that same token check (they start with "/api/"), accept POST only, and never
///    weaken auth: without a valid token they answer 401 before any handler runs.
///  - error responses never leak exception details.
/// This class is UI-free so it can be integration-tested on any OS.
/// </summary>
public sealed class DashboardHttpServer : IDisposable
{
    private bool _disposed;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly DashboardServerOptions _options;
    private readonly object _clientsSync = new();
    private readonly Dictionary<int, SseClient> _clients = [];
    private HttpListener? _listener;
    private CancellationTokenSource? _cancellation;
    private int _nextClientId;

    public DashboardHttpServer(DashboardServerOptions options) =>
        _options = options;

    public bool IsRunning => _listener is not null && _listener.IsListening;
    public int Port => _options.Port;
    private string Scheme => _options.UseHttps ? "https" : "http";
    public string Url => $"{Scheme}://localhost:{_options.Port}/";

    public event EventHandler<bool>? StateChanged;

    /// <summary>Synchronous teardown for owners that cannot await
    /// <see cref="StopAsync"/> (v2.4.0 Phase 0, CA1001: this class owns a
    /// CancellationTokenSource, so it must be disposable). Safe to call after
    /// StopAsync and more than once.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // v2.5 audit fix: Dispose used to skip the SSE client teardown that
        // StopAsync performs, leaving connected clients' writer tasks parked
        // on ReadAllAsync with their responses open. Run the same teardown.
        TeardownClients();
        try { _cancellation?.Cancel(); } catch (ObjectDisposedException) { }
        try { _listener?.Stop(); _listener?.Close(); } catch (Exception) { }
        _listener = null;
        _cancellation?.Dispose();
        _cancellation = null;
    }

    /// <summary>Completes every SSE client's channel and cancels its link
    /// token so writer tasks exit. Shared by StopAsync and Dispose.</summary>
    private List<SseClient> TeardownClients()
    {
        List<SseClient> clients;
        lock (_clientsSync)
        {
            clients = [.. _clients.Values];
            _clients.Clear();
        }
        foreach (var client in clients)
        {
            try { client.Channel.Writer.TryComplete(); } catch (Exception) { }
            try { client.Link.Cancel(); } catch (ObjectDisposedException) { }
        }
        return clients;
    }

    public void Start()
    {
        // v2.5 audit fix: a disposed server must not restart (its teardown
        // state can never be disposed a second time).
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsRunning) return;
        _cancellation = new CancellationTokenSource();
        var listener = new HttpListener();
        listener.Prefixes.Add($"{Scheme}://localhost:{_options.Port}/");
        listener.Prefixes.Add($"{Scheme}://127.0.0.1:{_options.Port}/");
        if (_options.AllowLanAccess)
            listener.Prefixes.Add($"{Scheme}://+:{_options.Port}/");
        try
        {
            listener.Start();
        }
        catch (Exception ex)
        {
            _options.Log?.Invoke($"Warning: Dashboard listener failed to start on {Scheme} port {_options.Port}: {ex.GetType().Name}: {ex.Message}");
            // v2.5 audit fix: the failed listener itself was leaked here.
            try { listener.Close(); } catch (Exception) { }
            _cancellation.Dispose();
            _cancellation = null;
            throw new InvalidOperationException($"Dashboard could not listen on {Scheme} port {_options.Port}: {ex.Message}", ex);
        }
        _options.Log?.Invoke($"Dashboard listening on {Url}");
        _listener = listener;
        StateChanged?.Invoke(this, true);
        _ = Task.Run(() => AcceptLoopAsync(_cancellation!.Token));
    }

    public async Task StopAsync()
    {
        if (!IsRunning) return;
        _options.Log?.Invoke($"Dashboard stopping ({Url}).");
        var listener = _listener!;
        _listener = null;
        try
        {
            var clients = TeardownClients();
            _cancellation?.Cancel();
            listener.Stop();
            listener.Close();
            // Short, bounded grace period for writer tasks; they also clean themselves up.
            var all = clients.Select(c => c.WriterTask).ToArray();
            if (all.Length > 0)
            {
                try { await Task.WhenAll(all).WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (Exception) { /* stopping must never throw */ }
            }
        }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
            StateChanged?.Invoke(this, false);
        }
    }

    /// <summary>Serializes the current snapshot once and enqueues it to every connected SSE client.
    /// Enqueueing never blocks: bounded drop-oldest channels discard the oldest frame instead.</summary>
    public async Task BroadcastAsync()
    {
        if (!IsRunning) return;
        string frame;
        try
        {
            var snapshot = await _options.SnapshotProvider(_cancellation?.Token ?? CancellationToken.None);
            frame = $"data: {JsonSerializer.Serialize(snapshot, JsonOpts)}\n\n";
        }
        catch (Exception ex)
        {
            _options.Log?.Invoke("Dashboard broadcast skipped: " + ex.GetType().Name);
            return;
        }
        List<SseClient> dead = [];
        lock (_clientsSync)
        {
            foreach (var (id, client) in _clients)
            {
                if (!client.Channel.Writer.TryWrite(frame))
                    dead.Add(client);
            }
            foreach (var client in dead) _clients.Remove(client.Id);
        }
        // v2.4.0 (Phase 0): a removed client whose channel was completed
        // elsewhere must also have its writer released, or the writer task
        // stays parked on ReadAllAsync and the response is never closed.
        foreach (var client in dead)
        {
            try { client.Channel.Writer.TryComplete(); } catch (Exception) { }
            try { client.Link.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null && _listener.IsListening)
        {
            var listener = _listener;
            HttpListenerContext context;
            // v2.9.1 (forensic fix): await the listener task DIRECTLY —
            // never GetContextAsync().WaitAsync(ct). WaitAsync abandons
            // the inner task when the token fires; the abandoned task
            // then faults with ObjectDisposedException (its internal
            // EndGetContext on the closed listener) and surfaces as an
            // UNOBSERVED task exception after every stop/start cycle
            // (the owner's application.log, three times on 2026-11-27:
            // 00:45:29, 00:48:36, 14:55:14). Every shutdown path in this
            // class (StopAsync, Dispose) cancels AND closes the
            // listener, which faults the pending get — the shutdown
            // filter below observes that exception and breaks the loop.
            try { context = await listener.GetContextAsync(); }
            catch (Exception) when (ct.IsCancellationRequested || _listener is null || !listener.IsListening) { break; }
            catch (Exception ex)
            {
                // v2.3.0 (Task 3): a non-shutdown accept failure used to be
                // swallowed by a bare continue with no record at all.
                _options.Log?.Invoke($"Dashboard accept loop error: {ex.GetType().Name}");
                continue;
            }
            // v2.3.0 (Task 4): do NOT pass the server token to Task.Run — if
            // shutdown cancelled it before the delegate started, the accepted
            // context would be abandoned without its response ever being
            // closed (HandleAsync's finally does that). The handler receives
            // the token and drops the connection itself on cancellation.
            _ = Task.Run(() => HandleAsync(context, ct), CancellationToken.None);
        }
    }

    private async Task HandleAsync(HttpListenerContext context, CancellationToken ct)
    {
        var path = context.Request.Url?.AbsolutePath ?? "/";
        try
        {
            if (path.StartsWith("/api/", StringComparison.Ordinal) || string.Equals(path, "/events", StringComparison.Ordinal))
            {
                var level = GetAuthLevel(context.Request);
                if (_options.RequireToken && level == DashboardAuthLevel.None)
                {
                    _options.Log?.Invoke($"Warning: Dashboard auth rejected (401) for {path}.");
                    context.Response.StatusCode = 401;
                    await WriteTextAsync(context, "Unauthorized", "text/plain; charset=utf-8", ct);
                    return;
                }
                // Read-only share links (v2.1.0) may read but never control:
                // the POST control routes answer 403 for the share token.
                if (level == DashboardAuthLevel.ReadOnly
                    && (path is "/api/monitoring/start" or "/api/monitoring/stop" or "/api/tools/run"))
                {
                    _options.Log?.Invoke($"Warning: Dashboard auth rejected (403, read-only token) for {path}.");
                    context.Response.StatusCode = 403;
                    await WriteJsonAsync(context, new { ok = false, error = "This link is read-only." }, ct);
                    return;
                }
            }
            // Token check: this guard runs before any routing below, and it covers
            // /api/monitoring/start|stop too (both start with "/api/"), so the new POST
            // endpoints are authenticated exactly like /api/snapshot and /events.
            switch (path)
            {
                case "/api/monitoring/start":
                case "/api/monitoring/stop":
                    await HandleMonitoringControlAsync(context, path, ct);
                    break;
                case "/api/tools/run":
                    await HandleToolsRunAsync(context, ct);
                    break;
                case "/":
                    // v2.9.2 (Bug 3): the page must never come from a
                    // browser cache — its script is version-locked to
                    // the serving app's API, and a stale cached page
                    // from an older install renders against a newer
                    // server (one plausible contributor to the owner's
                    // "stats live, charts blank" reports: the HTML was
                    // served with no Cache-Control at all).
                    context.Response.Headers["Cache-Control"] = "no-store";
                    await WriteTextAsync(context, _options.Html, "text/html; charset=utf-8", ct);
                    break;
                case "/manifest.webmanifest":
                    if (_options.WebAppManifest is null) { context.Response.StatusCode = 404; await WriteTextAsync(context, "Not found", "text/plain; charset=utf-8", ct); }
                    else await WriteTextAsync(context, _options.WebAppManifest, "application/manifest+json; charset=utf-8", ct);
                    break;
                case "/sw.js":
                    if (_options.ServiceWorkerScript is null) { context.Response.StatusCode = 404; await WriteTextAsync(context, "Not found", "text/plain; charset=utf-8", ct); }
                    else await WriteTextAsync(context, _options.ServiceWorkerScript, "text/javascript; charset=utf-8", ct);
                    break;
                case "/icon.png":
                    if (_options.PwaIconPng is null) { context.Response.StatusCode = 404; await WriteTextAsync(context, "Not found", "text/plain; charset=utf-8", ct); }
                    else
                    {
                        context.Response.ContentType = "image/png";
                        await context.Response.OutputStream.WriteAsync(_options.PwaIconPng, ct);
                    }
                    break;
                case "/api/snapshot":
                    await WriteJsonAsync(context, await Safe(_options.SnapshotProvider, ct), ct);
                    break;
                case "/api/traffic":
                    if (_options.TrafficProvider is null)
                    {
                        context.Response.StatusCode = 503;
                        await WriteJsonAsync(context, new { ok = false, error = "Live Traffic data is not available from this host." }, ct);
                    }
                    else await WriteJsonAsync(context, await Safe(_options.TrafficProvider, ct), ct);
                    break;
                case "/api/multi-targets":
                    if (_options.MultiTargetProvider is null)
                    {
                        context.Response.StatusCode = 503;
                        await WriteJsonAsync(context, new { ok = false, error = "Multi-target data is not available from this host." }, ct);
                    }
                    else await WriteJsonAsync(context, await Safe(_options.MultiTargetProvider, ct), ct);
                    break;
                case "/events":
                    await HandleEventsAsync(context, ct);
                    break;
                default:
                    context.Response.StatusCode = 404;
                    await WriteTextAsync(context, "Not found", "text/plain; charset=utf-8", ct);
                    break;
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // shutdown in progress — drop the connection
        }
        catch (Exception ex)
        {
            _options.Log?.Invoke($"Dashboard request {path} failed: {ex.GetType().Name}");
            try { context.Response.StatusCode = 500; } catch (Exception) { }
            try { await WriteTextAsync(context, "Internal server error.", "text/plain; charset=utf-8", ct); }
            catch (Exception) { }
        }
        finally
        {
            try { context.Response.Close(); } catch (Exception) { }
        }
    }

    private static async Task<object?> Safe(Func<CancellationToken, Task<object?>> provider, CancellationToken ct)
    {
        try { return await provider(ct); }
        catch (OperationCanceledException) { throw; }
        // Other provider faults propagate to the generic 500 handler; details go to the log only.
    }

    /// <summary>Authorization level of one request (v2.1.0): Full for the
    /// owner token, ReadOnly for the share token, None otherwise. When no
    /// access token is configured at all, every request is Full (the
    /// pre-2.1 behaviour when the token switch is off).</summary>
    private DashboardAuthLevel GetAuthLevel(HttpListenerRequest request)
    {
        if (string.IsNullOrEmpty(_options.AccessToken)) return DashboardAuthLevel.Full;
        string? presented = request.QueryString["t"];
        if (string.IsNullOrEmpty(presented)) presented = request.Headers["X-Dashboard-Token"];
        if (string.IsNullOrEmpty(presented)) return DashboardAuthLevel.None;
        // v2.4.0 (Phase 0): constant-time comparison — the dashboard can be
        // LAN-exposed, and an ordinal string compare leaks the token prefix
        // through response timing.
        if (TokenEquals(presented, _options.AccessToken))
            return DashboardAuthLevel.Full;
        if (!string.IsNullOrEmpty(_options.ReadOnlyToken)
            && TokenEquals(presented, _options.ReadOnlyToken))
            return DashboardAuthLevel.ReadOnly;
        return DashboardAuthLevel.None;
    }

    /// <summary>
    /// POST /api/monitoring/start and POST /api/monitoring/stop. Auth is enforced by the
    /// caller (HandleAsync's /api/* token guard, which runs before this method); this method
    /// only enforces the verb, the presence of a wired handler, and a safe JSON result shape.
    /// Success: 200 {"ok":true}. Handler-reported failure (e.g. already running, invalid
    /// interval): 409 {"ok":false,"error":...}. No handler wired: 503. Handler faults: a
    /// generic 500 with the details in the log only, like every other endpoint here.
    /// </summary>
    private async Task HandleMonitoringControlAsync(HttpListenerContext context, string path, CancellationToken ct)
    {
        if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = 405;
            context.Response.Headers["Allow"] = "POST";
            await WriteJsonAsync(context, new { ok = false, error = "Method not allowed. Use POST." }, ct);
            return;
        }
        var handler = path.EndsWith("/start", StringComparison.Ordinal)
            ? _options.StartMonitoring
            : _options.StopMonitoring;
        if (handler is null)
        {
            _options.Log?.Invoke($"Warning: Dashboard monitoring control {path} unavailable (503): no handler wired.");
            context.Response.StatusCode = 503;
            await WriteJsonAsync(context, new { ok = false, error = "Monitoring control is not available." }, ct);
            return;
        }
        (bool Ok, string? Error) result;
        try
        {
            result = await handler(ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _options.Log?.Invoke($"Dashboard monitoring control {path} failed: {ex.GetType().Name}");
            context.Response.StatusCode = 500;
            await WriteJsonAsync(context, new { ok = false, error = "Internal server error." }, ct);
            return;
        }
        if (!result.Ok)
        {
            _options.Log?.Invoke($"Warning: Dashboard monitoring control {path} refused (409): {result.Error ?? "Monitoring control failed."}");
            context.Response.StatusCode = 409;
            await WriteJsonAsync(context, new { ok = false, error = result.Error ?? "Monitoring control failed." }, ct);
            return;
        }
        _options.Log?.Invoke($"Dashboard monitoring control {path} succeeded.");
        await WriteJsonAsync(context, new { ok = true, error = (string?)null }, ct);
    }

    /// <summary>
    /// POST /api/tools/run (v1.9.0) with a JSON body {"tool":"ping|dns|http",
    /// "target":"..."}. Auth is enforced by HandleAsync's /api/* token guard
    /// before routing. Success: 200 {"ok":true,"result":...}. Bad body or an
    /// unsupported tool: 400. Handler-reported failure: 409. No handler: 503.
    /// </summary>
    private async Task HandleToolsRunAsync(HttpListenerContext context, CancellationToken ct)
    {
        if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = 405;
            context.Response.Headers["Allow"] = "POST";
            await WriteJsonAsync(context, new { ok = false, error = "Method not allowed. Use POST." }, ct);
            return;
        }
        if (_options.RunProbe is null)
        {
            _options.Log?.Invoke("Warning: Dashboard tools run unavailable (503): no handler wired.");
            context.Response.StatusCode = 503;
            await WriteJsonAsync(context, new { ok = false, error = "Quick tools are not available." }, ct);
            return;
        }
        DashboardProbeRequest request;
        try
        {
            // v2.9.0 (Part C, finding 20): the body read was unbounded —
            // an authenticated (possibly LAN-exposed) client could stream
            // an endless body and exhaust memory. A probe request is a
            // few hundred bytes; cap at 8 KB and answer 413 beyond it.
            const int maxBodyChars = 8192;
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            var buffer = new char[maxBodyChars + 1];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = await reader.ReadAsync(buffer.AsMemory(read, buffer.Length - read), ct);
                if (n == 0) break;
                read += n;
            }
            if (read > maxBodyChars)
            {
                context.Response.StatusCode = 413;
                await WriteJsonAsync(context, new { ok = false, error = "Request body too large." }, ct);
                return;
            }
            var body = new string(buffer, 0, read);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var tool = root.TryGetProperty("tool", out var t) ? t.GetString() : null;
            var target = root.TryGetProperty("target", out var tg) ? tg.GetString() : null;
            if (string.IsNullOrWhiteSpace(tool) || string.IsNullOrWhiteSpace(target))
            {
                context.Response.StatusCode = 400;
                await WriteJsonAsync(context, new { ok = false, error = "Both 'tool' and 'target' are required." }, ct);
                return;
            }
            request = new DashboardProbeRequest(tool.Trim().ToLowerInvariant(), target.Trim());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException)
        {
            context.Response.StatusCode = 400;
            await WriteJsonAsync(context, new { ok = false, error = "Request body must be JSON with 'tool' and 'target'." }, ct);
            return;
        }
        (bool Ok, string? Error, object? Result) result;
        try
        {
            result = await _options.RunProbe(request, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _options.Log?.Invoke($"Dashboard tools run failed: {ex.GetType().Name}");
            context.Response.StatusCode = 500;
            await WriteJsonAsync(context, new { ok = false, error = "Internal server error." }, ct);
            return;
        }
        if (!result.Ok)
        {
            _options.Log?.Invoke($"Warning: Dashboard tools run refused (409): {result.Error ?? "The probe failed."}");
            context.Response.StatusCode = 409;
            await WriteJsonAsync(context, new { ok = false, error = result.Error ?? "The probe failed." }, ct);
            return;
        }
        await WriteJsonAsync(context, new { ok = true, error = (string?)null, result = result.Result }, ct);
    }

    private async Task HandleEventsAsync(HttpListenerContext context, CancellationToken ct)
    {
        var response = context.Response;
        response.ContentType = "text/event-stream";
        response.Headers["Cache-Control"] = "no-cache";
        response.KeepAlive = true;

        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(32)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        int id;
        SseClient client;
        lock (_clientsSync)
        {
            id = _nextClientId++;
            client = new SseClient(id, channel);
            _clients[id] = client;
        }

        // Per-client writer task: the only place that performs socket I/O for this client.
        client.WriterTask = Task.Run(async () =>
        {
            try
            {
                await using var stream = response.OutputStream;
                using var writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };
                await writer.WriteAsync("retry: 3000\n\n");
                await foreach (var frame in channel.Reader.ReadAllAsync(client.Link.Token))
                    await writer.WriteAsync(frame);
            }
            catch (Exception)
            {
                // client disconnected or server stopping — the finally block removes it
            }
            finally
            {
                lock (_clientsSync) _clients.Remove(id);
                try { response.Close(); } catch (Exception) { }
                client.Link.Dispose();
            }
        }, CancellationToken.None);

        // Initial frame, then the broadcast loop pushes updates.
        // v2.4.0 (Phase 0): also wake when the writer task ends (client
        // disconnected) — parking only on the server token left one parked
        // handler per disconnected SSE client until the server stopped.
        try
        {
            var snapshot = await Safe(_options.SnapshotProvider, ct);
            client.Channel.Writer.TryWrite($"data: {JsonSerializer.Serialize(snapshot, JsonOpts)}\n\n");
            // WaitAsync instead of WhenAny+Task.Delay (CA2027 pattern, v2.5 audit).
            await client.WriterTask.WaitAsync(ct);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // request cancelled (disconnect/stop): complete the channel so the writer task exits
            try { client.Channel.Writer.TryComplete(); } catch (Exception) { }
        }
        catch (Exception ex)
        {
            // v2.3.0 (Task 3): a snapshot-provider fault on the events stream
            // used to be swallowed by the same catch as a client disconnect;
            // record it (the /api/snapshot path already surfaces these as 500).
            _options.Log?.Invoke($"Dashboard events stream failed: {ex.GetType().Name}");
            try { client.Channel.Writer.TryComplete(); } catch (Exception) { }
        }
        finally
        {
            try { client.Link.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private static async Task WriteTextAsync(HttpListenerContext context, string text, string contentType, CancellationToken ct)
    {
        context.Response.ContentType = contentType;
        var bytes = Encoding.UTF8.GetBytes(text);
        await context.Response.OutputStream.WriteAsync(bytes, ct);
    }

    private static async Task WriteJsonAsync(HttpListenerContext context, object? payload, CancellationToken ct)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOpts);
        await context.Response.OutputStream.WriteAsync(bytes, ct);
    }

    private static bool TokenEquals(string presented, string expected) =>
        System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(expected));

    /// <summary>Generates a cryptographically random URL-safe access token.</summary>
    public static string GenerateAccessToken()
    {
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private sealed class SseClient
    {
        public SseClient(int id, Channel<string> channel)
        {
            Id = id;
            Channel = channel;
            Link = new CancellationTokenSource();
        }

        public int Id { get; }
        public Channel<string> Channel { get; }
        public CancellationTokenSource Link { get; }
        public Task WriterTask { get; set; } = Task.CompletedTask;
    }
}
