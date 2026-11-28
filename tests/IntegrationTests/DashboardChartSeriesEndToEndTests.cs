using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Core.Time;
using Xunit;

namespace IntegrationTests;

/// <summary>
/// v2.9.1 (Item 2): end-to-end test of the web dashboard's MONITORING
/// chart series — the chain that drew nothing on the owner's machine
/// in 2.9.0 while the stat cards stayed alive, and that no test
/// covered (the only dashboard E2E pinned the traffic feed, and the
/// chart endpoint tests used stub providers). Known samples enter
/// REAL <see cref="TimeSeriesBuffer"/>s, are mapped by the REAL
/// production mapping (<see cref="DashboardSeries.FromBuffer"/> — the
/// code WebDashboardService itself now calls), and a real
/// <see cref="DashboardHttpServer"/> must serve those exact points on
/// GET /api/snapshot AND in the SSE stream. One series is stamped two
/// hours old: the server must serve it verbatim — windowing is the
/// client's decision (since 2.9.1 the client anchors the window to
/// the data; see DashboardAssets.windowAnchor and the harness
/// evidence in the 2.9.1 Stage A report).
/// NOTE: loopback HTTP is blocked in the Linux sandbox, so locally
/// this test fails environmentally like the other dashboard-HTTP
/// tests; it runs for real on Windows CI.
/// </summary>
public sealed class DashboardChartSeriesEndToEndTests
{
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static HttpClient Client(int port) => new() { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(10) };

    [Fact]
    public async Task Known_samples_reach_the_snapshot_series_and_the_sse_stream_verbatim()
    {
        // The owner's exact combination: 6 fresh samples, avg latency
        // 104.3 ms, plus one stale series the server must not drop.
        var t0 = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        var latency = new TimeSeriesBuffer(6000);
        var loss = new TimeSeriesBuffer(6000);
        for (var i = 0; i < 6; i++)
        {
            latency.Add(t0.AddSeconds(i * 10), 104.3);
            loss.Add(t0.AddSeconds(i * 10), i == 3 ? 100.0 : 0.0);
        }
        var staleBase = DateTimeOffset.UtcNow.AddHours(-2);
        var jitter = new TimeSeriesBuffer(6000);
        for (var i = 0; i < 3; i++)
            jitter.Add(staleBase.AddSeconds(i * 10), 55.5);

        object Snapshot() => new
        {
            monitoring = new { state = "Running", sampleCount = 6, availabilityPercent = 100.0, avgLatencyMs = 104.3, stabilityScore = 84.0 },
            about = new { version = "test", runtime = "test", publicIp = (string?)null },
            events = Array.Empty<object>(),
            series = new Dictionary<string, IReadOnlyList<double[]>>
            {
                ["lat"] = DashboardSeries.FromBuffer(latency),
                ["loss"] = DashboardSeries.FromBuffer(loss),
                ["jit"] = DashboardSeries.FromBuffer(jitter),
            },
        };

        var port = FreePort();
        var server = new DashboardHttpServer(new DashboardServerOptions
        {
            Port = port,
            RequireToken = true,
            AccessToken = "testtoken123",
            Html = DashboardAssets.Html,
            SnapshotProvider = _ => Task.FromResult<object?>(Snapshot()),
        });
        server.Start();
        try
        {
            using var client = Client(port);

            // 1) The snapshot endpoint serves the exact fed points.
            var response = await client.GetAsync("api/snapshot?t=testtoken123");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            // Stats alive in the same frame (the owner's combination):
            Assert.Equal(6, root.GetProperty("monitoring").GetProperty("sampleCount").GetInt32());
            Assert.Equal(104.3, root.GetProperty("monitoring").GetProperty("avgLatencyMs").GetDouble());

            var lat = root.GetProperty("series").GetProperty("lat");
            Assert.Equal(6, lat.GetArrayLength());
            for (var i = 0; i < 6; i++)
            {
                Assert.Equal(t0.AddSeconds(i * 10).ToUnixTimeSeconds(), lat[i][0].GetDouble());
                Assert.Equal(104.3, lat[i][1].GetDouble());
            }
            var lossSeries = root.GetProperty("series").GetProperty("loss");
            Assert.Equal(6, lossSeries.GetArrayLength());
            Assert.Equal(100.0, lossSeries[3][1].GetDouble());
            // The stale series is served verbatim — never dropped or
            // re-stamped server-side:
            var jit = root.GetProperty("series").GetProperty("jit");
            Assert.Equal(3, jit.GetArrayLength());
            for (var i = 0; i < 3; i++)
            {
                Assert.Equal(staleBase.AddSeconds(i * 10).ToUnixTimeSeconds(), jit[i][0].GetDouble());
                Assert.Equal(55.5, jit[i][1].GetDouble());
            }

            // 2) The SSE stream pushes the same series to subscribers.
            using var stream = await client.GetStreamAsync("events?t=testtoken123");
            var buffer = new byte[16384];
            var sb = new StringBuilder();
            using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var firstUnix = t0.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            while (!sb.ToString().Contains(firstUnix))
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token);
                Assert.True(read > 0, "SSE stream closed before a snapshot frame arrived");
                sb.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }
            Assert.Contains("\"lat\"", sb.ToString());
            Assert.Contains("104.3", sb.ToString());
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task Dashboard_page_is_served_no_store_with_the_chart_error_surface()
    {
        // v2.9.2 (Bug 3): the page is version-locked to the serving
        // app's API, so it must never be answered from a browser cache
        // (it was served with no Cache-Control at all), and it must
        // carry the chart-error bar the draw path reports into.
        var port = FreePort();
        var server = new DashboardHttpServer(new DashboardServerOptions
        {
            Port = port,
            RequireToken = true,
            AccessToken = "testtoken123",
            Html = DashboardAssets.Html,
            SnapshotProvider = _ => Task.FromResult<object?>(null),
        });
        server.Start();
        try
        {
            using var client = Client(port);
            var response = await client.GetAsync("?t=testtoken123");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.TryGetValues("Cache-Control", out var cache),
                "the dashboard page must carry a Cache-Control header");
            Assert.Contains("no-store", string.Join(",", cache));
            var html = await response.Content.ReadAsStringAsync();
            Assert.Contains("id=\"chartError\"", html);
            Assert.Contains("function safeDraw(fn)", html);
        }
        finally { await server.StopAsync(); }
    }
}
