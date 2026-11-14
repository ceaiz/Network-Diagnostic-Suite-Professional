using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using NetworkDiagnostic.Core.Services;
using Xunit;

namespace IntegrationTests;

/// <summary>v1.9.0 web-dashboard quick tools: POST /api/tools/run enforces the
/// /api/* token check, accepts POST only, validates the JSON body, answers 503
/// without a handler and 409 on handler-reported failures.</summary>
public sealed class DashboardToolsRunTests
{
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static DashboardHttpServer CreateServer(int port,
        Func<DashboardProbeRequest, CancellationToken, Task<(bool Ok, string? Error, object? Result)>>? runProbe) =>
        new(new DashboardServerOptions
        {
            Port = port,
            RequireToken = true,
            AccessToken = "testtoken123",
            Html = "<html>dashboard-test</html>",
            SnapshotProvider = _ => Task.FromResult<object?>(new { hello = "world" }),
            TopologyProvider = _ => Task.FromResult<object?>(new { nodes = Array.Empty<object>(), edges = Array.Empty<object>() }),
            RunProbe = runProbe
        });

    private static HttpClient Client(int port) => new() { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(10) };

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    [Fact]
    public async Task Run_without_token_returns_401_and_handler_is_not_called()
    {
        var port = FreePort();
        var calls = 0;
        var server = CreateServer(port, (req, ct) => { calls++; return Task.FromResult((true, (string?)null, (object?)new { })); });
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.PostAsync("api/tools/run", Json("{\"tool\":\"ping\",\"target\":\"1.1.1.1\"}"));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(0, calls);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Run_with_valid_body_returns_result()
    {
        var port = FreePort();
        DashboardProbeRequest? seen = null;
        var server = CreateServer(port, (req, ct) =>
        {
            seen = req;
            return Task.FromResult((true, (string?)null, (object?)new { tool = req.Tool, reachable = true }));
        });
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.PostAsync("api/tools/run?t=testtoken123", Json("{\"tool\":\"Ping\",\"target\":\"1.1.1.1\"}"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("\"ok\":true", body);
            Assert.Contains("\"reachable\":true", body);
            Assert.Equal("ping", seen?.Tool); // normalized to lowercase
            Assert.Equal("1.1.1.1", seen?.Target);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Run_with_missing_target_returns_400()
    {
        var port = FreePort();
        var server = CreateServer(port, (req, ct) => Task.FromResult((true, (string?)null, (object?)null)));
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.PostAsync("api/tools/run?t=testtoken123", Json("{\"tool\":\"ping\"}"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Run_without_handler_returns_503()
    {
        var port = FreePort();
        var server = CreateServer(port, null);
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.PostAsync("api/tools/run?t=testtoken123", Json("{\"tool\":\"ping\",\"target\":\"1.1.1.1\"}"));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Run_handler_failure_returns_409()
    {
        var port = FreePort();
        var server = CreateServer(port, (req, ct) => Task.FromResult((false, (string?)"Unknown tool.", (object?)null)));
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.PostAsync("api/tools/run?t=testtoken123", Json("{\"tool\":\"nope\",\"target\":\"x\"}"));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("Unknown tool.", body);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Run_with_get_returns_405()
    {
        var port = FreePort();
        var server = CreateServer(port, (req, ct) => Task.FromResult((true, (string?)null, (object?)null)));
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.GetAsync("api/tools/run?t=testtoken123");
            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        }
        finally { await server.StopAsync(); }
    }
}
