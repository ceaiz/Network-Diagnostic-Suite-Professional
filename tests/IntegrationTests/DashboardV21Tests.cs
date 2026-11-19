using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using NetworkDiagnostic.Core.Services;
using Xunit;

namespace IntegrationTests;

/// <summary>v2.1.0 web-dashboard integration tests: read-only share token
/// (reads allowed, control POSTs refused with 403), owner token unaffected,
/// and the PWA asset routes (manifest / service worker / icon).</summary>
public sealed class DashboardV21Tests
{
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static DashboardHttpServer CreateServer(int port) =>
        new(new DashboardServerOptions
        {
            Port = port,
            RequireToken = true,
            AccessToken = "ownertoken",
            ReadOnlyToken = "sharetoken",
            Html = "<html>dashboard-test</html>",
            SnapshotProvider = _ => Task.FromResult<object?>(new { hello = "world" }),
            TopologyProvider = _ => Task.FromResult<object?>(new { nodes = Array.Empty<object>() }),
            StartMonitoring = _ => Task.FromResult<(bool, string?)>((true, null)),
            WebAppManifest = "{\"name\":\"NetDiag\"}",
            ServiceWorkerScript = "self.addEventListener('fetch',()=>{});",
            PwaIconPng = [0x89, 0x50, 0x4E, 0x47]
        });

    private static HttpClient Client(int port) => new() { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(10) };

    [Fact]
    public async Task Share_token_can_read_snapshot_but_not_control()
    {
        var port = FreePort();
        var server = CreateServer(port);
        server.Start();
        try
        {
            using var client = Client(port);

            var read = await client.GetAsync("api/snapshot?t=sharetoken");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);

            var control = await client.PostAsync("api/monitoring/start?t=sharetoken",
                new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Forbidden, control.StatusCode);

            var ownerControl = await client.PostAsync("api/monitoring/start?t=ownertoken",
                new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, ownerControl.StatusCode);

            var anonymous = await client.GetAsync("api/snapshot");
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Pwa_assets_are_served_without_a_token()
    {
        var port = FreePort();
        var server = CreateServer(port);
        server.Start();
        try
        {
            using var client = Client(port);

            var manifest = await client.GetAsync("manifest.webmanifest");
            Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
            Assert.Contains("NetDiag", await manifest.Content.ReadAsStringAsync());

            var sw = await client.GetAsync("sw.js");
            Assert.Equal(HttpStatusCode.OK, sw.StatusCode);
            Assert.Contains("fetch", await sw.Content.ReadAsStringAsync());

            var icon = await client.GetAsync("icon.png");
            Assert.Equal(HttpStatusCode.OK, icon.StatusCode);
            Assert.Equal("image/png", icon.Content.Headers.ContentType?.MediaType);
        }
        finally { await server.StopAsync(); }
    }
}
