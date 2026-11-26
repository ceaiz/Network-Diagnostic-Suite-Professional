using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using NetworkDiagnostic.Core.Services;
using Xunit;

namespace IntegrationTests;

/// <summary>
/// v2.8.0 Part E: the chart-parity endpoints GET /api/traffic and
/// GET /api/multi-targets on <see cref="DashboardHttpServer"/>. They sit
/// behind the same /api/* token check as every other route, serve the
/// wired provider's payload verbatim, and answer an honest 503 (never
/// empty fake data) when the host wired no provider — the headless
/// Service host case.
/// </summary>
public sealed class DashboardChartEndpointsTests
{
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static DashboardHttpServer CreateServer(int port,
        Func<CancellationToken, Task<object?>>? traffic = null,
        Func<CancellationToken, Task<object?>>? targets = null) =>
        new(new DashboardServerOptions
        {
            Port = port,
            RequireToken = true,
            AccessToken = "testtoken123",
            Html = "<html>dashboard-test</html>",
            SnapshotProvider = _ => Task.FromResult<object?>(new { hello = "world" }),
            TrafficProvider = traffic,
            MultiTargetProvider = targets
        });

    private static HttpClient Client(int port) => new() { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(10) };

    [Fact]
    public async Task Traffic_endpoint_serves_the_provider_payload()
    {
        var port = FreePort();
        var server = CreateServer(port,
            traffic: _ => Task.FromResult<object?>(new { running = true, protocols = new[] { new { label = "Https", value = 42.0 } } }));
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.GetAsync("api/traffic?t=testtoken123");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await response.Content.ReadAsStringAsync();
            Assert.Contains("\"running\":true", json);
            Assert.Contains("\"label\":\"Https\"", json);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task MultiTargets_endpoint_serves_persisted_history_payload()
    {
        var port = FreePort();
        var server = CreateServer(port,
            targets: _ => Task.FromResult<object?>(new
            {
                latencyWarningMs = 150.0,
                series = new[]
                {
                    new { name = "uphost", host = "uphost.example",
                          points = new object?[][] { [1_700_000_000.0, 25.0], [1_700_000_005.0, null] } }
                }
            }));
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.GetAsync("api/multi-targets?t=testtoken123");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await response.Content.ReadAsStringAsync();
            Assert.Contains("\"host\":\"uphost.example\"", json);
            Assert.Contains("null", json); // the unreachable probe rides as a gap point
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Chart_endpoints_answer_503_without_a_provider()
    {
        var port = FreePort();
        var server = CreateServer(port);
        server.Start();
        try
        {
            using var client = Client(port);
            Assert.Equal(HttpStatusCode.ServiceUnavailable,
                (await client.GetAsync("api/traffic?t=testtoken123")).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable,
                (await client.GetAsync("api/multi-targets?t=testtoken123")).StatusCode);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Chart_endpoints_require_the_token()
    {
        var port = FreePort();
        var server = CreateServer(port,
            traffic: _ => Task.FromResult<object?>(new { running = false }));
        server.Start();
        try
        {
            using var client = Client(port);
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.GetAsync("api/traffic")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.GetAsync("api/multi-targets")).StatusCode);
        }
        finally { await server.StopAsync(); }
    }
}
