using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using NetworkDiagnostic.Core.Services;
using Xunit;

namespace IntegrationTests;

/// <summary>v1.7.0 web-dashboard monitoring-control tests: POST /api/monitoring/start|stop
/// enforce the same token check as every other /api/* route, accept POST only, answer 503
/// when no handler is wired, surface handler failures as 409, and never leak handler
/// exception details in a 500 body.</summary>
public sealed class DashboardMonitoringControlTests
{
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static DashboardHttpServer CreateServer(int port, bool requireToken,
        Func<CancellationToken, Task<(bool Ok, string? Error)>>? start = null,
        Func<CancellationToken, Task<(bool Ok, string? Error)>>? stop = null,
        Action<string>? log = null) =>
        new(new DashboardServerOptions
        {
            Port = port,
            RequireToken = requireToken,
            AccessToken = "testtoken123",
            Html = "<html>dashboard-test</html>",
            SnapshotProvider = _ => Task.FromResult<object?>(new { hello = "world" }),
            TopologyProvider = _ => Task.FromResult<object?>(new { nodes = Array.Empty<object>(), edges = Array.Empty<object>() }),
            StartMonitoring = start,
            StopMonitoring = stop,
            Log = log
        });

    private static HttpClient Client(int port) => new() { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(10) };

    private static StringContent EmptyJson() => new(string.Empty, Encoding.UTF8, "application/json");

    [Fact]
    public async Task Start_without_token_returns_401_and_handler_is_not_called()
    {
        var port = FreePort();
        var calls = 0;
        var server = CreateServer(port, requireToken: true,
            start: _ => { calls++; return Task.FromResult((true, (string?)null)); });
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.PostAsync("api/monitoring/start", EmptyJson());
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(0, calls);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Start_with_wrong_token_returns_401()
    {
        var port = FreePort();
        var calls = 0;
        var server = CreateServer(port, requireToken: true,
            start: _ => { calls++; return Task.FromResult((true, (string?)null)); });
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.PostAsync("api/monitoring/start?t=wrong", EmptyJson());
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(0, calls);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Start_with_query_token_calls_handler_and_returns_ok_json()
    {
        var port = FreePort();
        var calls = 0;
        var server = CreateServer(port, requireToken: true,
            start: _ => { calls++; return Task.FromResult((true, (string?)null)); });
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.PostAsync("api/monitoring/start?t=testtoken123", EmptyJson());
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(1, calls);
            Assert.Contains("\"ok\":true", await response.Content.ReadAsStringAsync());
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Stop_with_header_token_calls_handler()
    {
        var port = FreePort();
        var calls = 0;
        var server = CreateServer(port, requireToken: true,
            stop: _ => { calls++; return Task.FromResult((true, (string?)null)); });
        server.Start();
        try
        {
            using var client = Client(port);
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/monitoring/stop");
            request.Headers.Add("X-Dashboard-Token", "testtoken123");
            request.Content = EmptyJson();
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(1, calls);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Get_on_start_returns_405_and_does_not_call_handler()
    {
        var port = FreePort();
        var calls = 0;
        var server = CreateServer(port, requireToken: true,
            start: _ => { calls++; return Task.FromResult((true, (string?)null)); });
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.GetAsync("api/monitoring/start?t=testtoken123");
            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
            Assert.Equal(0, calls);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Start_without_wired_handler_returns_503()
    {
        var port = FreePort();
        var server = CreateServer(port, requireToken: true);
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.PostAsync("api/monitoring/start?t=testtoken123", EmptyJson());
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Contains("\"ok\":false", await response.Content.ReadAsStringAsync());
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Handler_failure_returns_409_with_the_user_facing_error()
    {
        var port = FreePort();
        var server = CreateServer(port, requireToken: true,
            start: _ => Task.FromResult((false, (string?)"Monitoring is already running.")));
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.PostAsync("api/monitoring/start?t=testtoken123", EmptyJson());
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("\"ok\":false", body);
            Assert.Contains("already running", body);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Handler_fault_returns_generic_500_without_details()
    {
        var port = FreePort();
        var logs = new List<string>();
        var server = CreateServer(port, requireToken: true, log: logs.Add,
            start: _ => throw new InvalidOperationException("SECRET-ENGINE-DETAILS"));
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.PostAsync("api/monitoring/start?t=testtoken123", EmptyJson());
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("SECRET-ENGINE-DETAILS", body);
            Assert.Contains("Internal server error", body);
            await Task.Delay(200);
            Assert.Contains(logs, l => l.Contains("api/monitoring/start"));
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Token_disabled_allows_open_control_access()
    {
        var port = FreePort();
        var calls = 0;
        var server = CreateServer(port, requireToken: false,
            stop: _ => { calls++; return Task.FromResult((true, (string?)null)); });
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.PostAsync("api/monitoring/stop", EmptyJson());
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(1, calls);
        }
        finally { await server.StopAsync(); }
    }
}
