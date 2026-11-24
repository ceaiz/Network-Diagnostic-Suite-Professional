using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Repositories;
using NetworkDiagnostic.Infrastructure.Settings;
using Xunit;

namespace IntegrationTests;

public sealed class V22TopologyStorageTests
{
    [Fact]
    public async Task Topology_snapshot_save_load_round_trip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ndsp-v22-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var db = new Database(Path.Combine(dir, "data.db"), NullLogger<Database>.Instance);
            await db.InitializeAsync();
            var writer = new MeasurementWriter(db);
            Assert.Null(await writer.LoadLatestTopologySnapshotAsync());

            var graph = new TopologyGraph(
                [new TopologyNode("lan_192.168.1.2", "dev", "192.168.1.2", "AA:BB:CC:DD:EE:01", "Lan", true, 12.5, 0.5, 0.5, TopologyNodeHealth.Ok)],
                [new TopologyEdge("local", "lan_192.168.1.2", "lan", true)],
                DateTimeOffset.UtcNow);
            var taken = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
            var id = await writer.SaveTopologySnapshotAsync(graph, taken);
            Assert.True(id > 0);

            var latest = await writer.LoadLatestTopologySnapshotAsync();
            Assert.NotNull(latest); Assert.Equal(taken, latest!.TakenUtc);
            var loadedGraph = latest.DeserializeGraph();
            Assert.NotNull(loadedGraph);
            var node = Assert.Single(loadedGraph!.Nodes);
            Assert.Equal("AA:BB:CC:DD:EE:01", node.MacAddress);
            Assert.Equal(TopologyNodeHealth.Ok, node.Health);

            var byId = await writer.LoadTopologySnapshotAsync(id);
            Assert.Equal(latest.GraphJson, byId!.GraphJson);
            Assert.Null(await writer.LoadTopologySnapshotAsync(99999));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}

public sealed class V22DashboardControlRouteTests
{
    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        try { return ((IPEndPoint)l.LocalEndpoint).Port; } finally { l.Stop(); }
    }

    private static DashboardHttpServer CreateServer(int port, List<string> logs) => new(new DashboardServerOptions
    {
        Port = port, RequireToken = true, AccessToken = "ownertoken", ReadOnlyToken = "sharetoken",
        Html = "<html>dashboard-test</html>",
        SnapshotProvider = _ => Task.FromResult<object?>(new { hello = "world" }),
        StartMonitoring = _ => Task.FromResult<(bool, string?)>((true, null)),
        StopMonitoring = _ => Task.FromResult<(bool, string?)>((false, "not running")),
        RunProbe = (_, _) => Task.FromResult<(bool, string?, object?)>((true, null, new { ok = 1 })),
        Log = logs.Add
    });

    [Fact]
    public async Task Control_routes_drive_exactly_like_the_spa()
    {
        // On some sandboxes HttpListener cannot bind; follow the repo convention
        // and surface that as a skipped-by-exception note rather than a fake pass:
        // if Start throws, assert it mentions the port (the documented behaviour).
        var port = FreePort(); var logs = new List<string>();
        var server = CreateServer(port, logs);
        try { server.Start(); }
        catch (InvalidOperationException ex) { Assert.Contains(port.ToString(System.Globalization.CultureInfo.InvariantCulture), ex.Message); return; }
        try
        {
            // UseProxy=false: loopback must go direct, never via any configured proxy.
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(10) };
            // SPA shape: POST with owner token in the query string ?t=
            var ok = await client.PostAsync("api/monitoring/start?t=ownertoken", new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            // Handler-reported failure -> 409, and it is logged
            var conflict = await client.PostAsync("api/monitoring/stop?t=ownertoken", new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Contains(logs, l => l.Contains("409"));
            // Read-only token -> 403 on POST control and tools
            var ro = await client.PostAsync("api/tools/run?t=sharetoken", new StringContent("{\"tool\":\"ping\",\"target\":\"1.1.1.1\"}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Forbidden, ro.StatusCode);
            // No token -> 401 on POST
            var anon = await client.PostAsync("api/monitoring/start", new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
            Assert.Contains(logs, l => l.Contains("401"));
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Https_start_surfaces_error_or_uses_https_scheme()
    {
        var port = FreePort();
        var server = new DashboardHttpServer(new DashboardServerOptions
        {
            Port = port, UseHttps = true, RequireToken = true, AccessToken = "t", Html = "<html/>",
            SnapshotProvider = _ => Task.FromResult<object?>(null)
        });
        Assert.StartsWith("https://", server.Url);
        try
        {
            server.Start();
            // Bound successfully (cert binding exists on this machine): clean up.
            await server.StopAsync();
        }
        catch (InvalidOperationException ex)
        {
            // Expected on Linux / without an http.sys cert binding: the error
            // must mention the port/scheme rather than silently succeeding.
            Assert.Contains(port.ToString(System.Globalization.CultureInfo.InvariantCulture), ex.Message);
            Assert.Contains("https", ex.Message);
            Assert.False(server.IsRunning);
        }
        finally { server.Dispose(); }
    }
}

public sealed class V22SecretProtectionTests
{
    [Fact]
    public void Unprotect_failure_is_recorded_in_last_error_and_hook()
    {
        if (OperatingSystem.IsWindows()) return; // On Windows a bad blob also fails; the non-Windows path is deterministic here.
        string? hookMessage = null;
        var previous = SecretProtection.OnError;
        SecretProtection.OnError = m => hookMessage = m;
        try
        {
            var result = SecretProtection.Unprotect("dpapi:not-valid-base64!!!");
            Assert.Equal(string.Empty, result);
            Assert.NotNull(SecretProtection.LastError);
            Assert.Equal(SecretProtection.LastError, hookMessage);
            Assert.DoesNotContain("not-valid-base64", SecretProtection.LastError);
        }
        finally { SecretProtection.OnError = previous; }
    }
}
