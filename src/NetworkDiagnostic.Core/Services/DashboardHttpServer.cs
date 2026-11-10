using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace NetworkDiagnostic.Core.Services;

/// <summary>Immutable configuration for <see cref="DashboardHttpServer"/>.</summary>
public sealed class DashboardServerOptions
{
    public int Port { get; init; } = 8787;
    public bool RequireToken { get; init; } = true;
    public string AccessToken { get; init; } = string.Empty;
    public string Html { get; init; } = string.Empty;
    public Func<CancellationToken, Task<object?>> SnapshotProvider { get; init; } = _ => Task.FromResult<object?>(null);
    public Func<CancellationToken, Task<object?>> TopologyProvider { get; init; } = _ => Task.FromResult<object?>(null);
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
///  - error responses never leak exception details.
/// This class is UI-free so it can be integration-tested on any OS.
/// </summary>
public sealed class DashboardHttpServer
{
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
    public string Url => $"http://localhost:{_options.Port}/";

    public event EventHandler<bool>? StateChanged;

    public void Start()
    {
        if (IsRunning) return;
        _cancellation = new CancellationTokenSource();
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{_options.Port}/");
        listener.Prefixes.Add($"http://127.0.0.1:{_options.Port}/");
        try
        {
            listener.Start();
        }
        catch (Exception ex)
        {
            _cancellation.Dispose();
            _cancellation = null;
            throw new InvalidOperationException($"Dashboard could not listen on port {_options.Port}: {ex.Message}", ex);
        }
        _listener = listener;
        StateChanged?.Invoke(this, true);
        _ = Task.Run(() => AcceptLoopAsync(_cancellation!.Token));
    }

    public async Task StopAsync()
    {
        if (!IsRunning) return;
        var listener = _listener!;
        _listener = null;
        try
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
            }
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
        List<int> dead = [];
        lock (_clientsSync)
        {
            foreach (var (id, client) in _clients)
            {
                if (!client.Channel.Writer.TryWrite(frame))
                    dead.Add(id);
            }
            foreach (var id in dead) _clients.Remove(id);
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null && _listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync().WaitAsync(ct); }
            catch (Exception) when (ct.IsCancellationRequested || _listener is null || !_listener.IsListening) { break; }
            catch (Exception) { continue; }
            _ = Task.Run(() => HandleAsync(context, ct), ct);
        }
    }

    private async Task HandleAsync(HttpListenerContext context, CancellationToken ct)
    {
        var path = context.Request.Url?.AbsolutePath ?? "/";
        try
        {
            if (path.StartsWith("/api/", StringComparison.Ordinal) || string.Equals(path, "/events", StringComparison.Ordinal))
            {
                if (_options.RequireToken && !IsAuthorized(context.Request))
                {
                    context.Response.StatusCode = 401;
                    await WriteTextAsync(context, "Unauthorized", "text/plain; charset=utf-8", ct);
                    return;
                }
            }
            switch (path)
            {
                case "/":
                    await WriteTextAsync(context, _options.Html, "text/html; charset=utf-8", ct);
                    break;
                case "/api/snapshot":
                    await WriteJsonAsync(context, await Safe(_options.SnapshotProvider, ct), ct);
                    break;
                case "/api/topology":
                    await WriteJsonAsync(context, await Safe(_options.TopologyProvider, ct), ct);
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

    private bool IsAuthorized(HttpListenerRequest request)
    {
        if (string.IsNullOrEmpty(_options.AccessToken)) return true;
        var query = request.QueryString["t"];
        if (!string.IsNullOrEmpty(query) &&
            string.Equals(query, _options.AccessToken, StringComparison.Ordinal))
            return true;
        var header = request.Headers["X-Dashboard-Token"];
        return !string.IsNullOrEmpty(header) &&
               string.Equals(header, _options.AccessToken, StringComparison.Ordinal);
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
            }
        }, CancellationToken.None);

        // Initial frame, then the broadcast loop pushes updates.
        try
        {
            var snapshot = await Safe(_options.SnapshotProvider, ct);
            client.Channel.Writer.TryWrite($"data: {JsonSerializer.Serialize(snapshot, JsonOpts)}\n\n");
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (Exception)
        {
            // request cancelled (disconnect/stop): complete the channel so the writer task exits
            try { client.Channel.Writer.TryComplete(); } catch (Exception) { }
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
