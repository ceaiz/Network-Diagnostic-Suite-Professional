using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using NetworkDiagnostic.Core.Services;
using Xunit;

namespace IntegrationTests;

/// <summary>v1.5.1 web-dashboard server integration tests: snapshot endpoint, 404, token
/// enforcement (query + header, incl. EventSource-compatible query tokens), generic 500s and
/// SSE isolation (a dead client never breaks the others).</summary>
public sealed class DashboardHttpServerTests
{
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static DashboardHttpServer CreateServer(int port, bool requireToken, Action<string>? log = null,
        Func<CancellationToken, Task<object?>>? snapshot = null) =>
        new(new DashboardServerOptions
        {
            Port = port,
            RequireToken = requireToken,
            AccessToken = "testtoken123",
            Html = "<html>dashboard-test</html>",
            SnapshotProvider = snapshot ?? (_ => Task.FromResult<object?>(new { hello = "world", n = 1 })),
            TopologyProvider = _ => Task.FromResult<object?>(new { nodes = Array.Empty<object>(), edges = Array.Empty<object>() }),
            Log = log
        });

    private static HttpClient Client(int port) => new() { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(10) };

    [Fact]
    public async Task Snapshot_endpoint_returns_camel_case_json()
    {
        var port = FreePort();
        var server = CreateServer(port, requireToken: true);
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.GetAsync("api/snapshot?t=testtoken123");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await response.Content.ReadAsStringAsync();
            Assert.Contains("\"hello\":\"world\"", json);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Unknown_path_returns_404()
    {
        var port = FreePort();
        var server = CreateServer(port, requireToken: false);
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.GetAsync("no/such/path");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Root_serves_the_embedded_html()
    {
        var port = FreePort();
        var server = CreateServer(port, requireToken: false);
        server.Start();
        try
        {
            using var client = Client(port);
            var html = await client.GetStringAsync("");
            Assert.Contains("dashboard-test", html);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Token_is_required_for_api_and_events_but_not_for_root()
    {
        var port = FreePort();
        var server = CreateServer(port, requireToken: true);
        server.Start();
        try
        {
            using var client = Client(port);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/snapshot")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/snapshot?t=wrong")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("events")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("")).StatusCode); // static page stays open

            using var request = new HttpRequestMessage(HttpMethod.Get, "api/snapshot");
            request.Headers.Add("X-Dashboard-Token", "testtoken123");
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(request)).StatusCode);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Token_disabled_allows_open_access()
    {
        var port = FreePort();
        var server = CreateServer(port, requireToken: false);
        server.Start();
        try
        {
            using var client = Client(port);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("api/snapshot")).StatusCode);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Snapshot_provider_failure_returns_generic_500_without_details()
    {
        var port = FreePort();
        var logs = new List<string>();
        var server = CreateServer(port, requireToken: false, log: logs.Add,
            snapshot: _ => throw new InvalidOperationException("SECRET-DB-CONNECTION-DETAILS"));
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.GetAsync("api/snapshot");
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("SECRET-DB-CONNECTION-DETAILS", body);
            Assert.Contains("Internal server error", body);
            await Task.Delay(200);
            Assert.Contains(logs, l => l.Contains("api/snapshot")); // the real reason went to the log
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Sse_client_receives_initial_frame_and_broadcasts()
    {
        var port = FreePort();
        var server = CreateServer(port, requireToken: true);
        server.Start();
        try
        {
            using var client = Client(port);
            using var stream = await client.GetStreamAsync("events?t=testtoken123");
            var buffer = new byte[4096];
            var sb = new StringBuilder();

            // TCP may split the retry line and the data frame — read until a data frame arrives.
            while (!sb.ToString().Contains("data: {\"hello\":\"world\""))
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length)).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(read > 0, "stream closed before the initial frame");
                sb.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }
            var text = sb.ToString();
            Assert.StartsWith("retry:", text);
            Assert.Contains("data: {\"hello\":\"world\"", text);

            // A subsequent broadcast reaches the same stream.
            await server.BroadcastAsync();
            var read2 = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length)).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains("data: {\"hello\":\"world\"", Encoding.UTF8.GetString(buffer, 0, read2));
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task A_disconnected_sse_client_does_not_break_others()
    {
        var port = FreePort();
        var server = CreateServer(port, requireToken: false);
        server.Start();
        try
        {
            using var clientA = Client(port);
            using var clientB = Client(port);
            var streamA = await clientA.GetStreamAsync("events");
            var streamB = await clientB.GetStreamAsync("events");

            var bufferA = new byte[8192];
            var bufferB = new byte[8192];
            var warmupA = await streamA.ReadAsync(bufferA.AsMemory(0, bufferA.Length));
            var warmupB = await streamB.ReadAsync(bufferB.AsMemory(0, bufferB.Length));
            Assert.True(warmupA > 0 && warmupB > 0);

            // Client A vanishes without a graceful close.
            clientA.CancelPendingRequests();
            streamA.Dispose();
            await Task.Delay(500);

            // The server must still broadcast to client B without any exception escaping.
            var broadcast = server.BroadcastAsync();
            var completed = await Task.WhenAny(broadcast, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.Equal(broadcast, completed);
            await broadcast;

            // Real sockets deliver asynchronously — allow up to three broadcasts for the frame
            // to become readable; the assertion is that client B is NOT broken by client A's death.
            var read = 0;
            for (var attempt = 0; attempt < 3 && read == 0; attempt++)
            {
                try
                {
                    read = await streamB.ReadAsync(bufferB.AsMemory(0, bufferB.Length)).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (TimeoutException)
                {
                    await server.BroadcastAsync();
                }
            }
            Assert.True(read > 0, "client B still receives frames after client A disconnected");
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task StopAsync_cleans_up_and_state_events_fire()
    {
        var port = FreePort();
        var server = CreateServer(port, requireToken: false);
        var states = new List<bool>();
        server.StateChanged += (_, running) => states.Add(running);
        server.Start();
        Assert.True(server.IsRunning);
        await server.StopAsync();
        Assert.False(server.IsRunning);
        Assert.Contains(true, states);
        Assert.Contains(false, states);
    }
}
