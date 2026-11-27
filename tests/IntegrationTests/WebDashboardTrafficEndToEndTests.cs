using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Network;
using Xunit;

namespace IntegrationTests;

/// <summary>
/// v2.9.0 (Part 0, item 4): REAL end-to-end test of the web dashboard's
/// Live Traffic feed — the chain that was dead on the owner's machine in
/// v2.8.0 while every pre-existing test stayed green. Frames enter through
/// the real pipeline entry point (<see cref="LiveCaptureService.IngestFrame"/>),
/// the dashboard payload is built from the REAL aggregator (the same
/// shape the desktop host's WebDashboardService produces), and a real
/// <see cref="DashboardHttpServer"/> must serve it on GET /api/traffic
/// AND push it to an SSE subscriber on /events. The desktop-side half of
/// the fix (the inspector's chart tick driving the broadcast) is covered
/// by the WebDashboardService subscription; this test pins the transport
/// half so a regression in either half fails CI.
/// NOTE: loopback HTTP is blocked in the Linux sandbox, so locally this
/// test fails environmentally like the other dashboard-HTTP tests; it
/// runs for real on Windows CI.
/// </summary>
public sealed class WebDashboardTrafficEndToEndTests
{
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static HttpClient Client(int port) => new() { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>The machine's own first non-loopback IPv4 address — the
    /// fed frames must originate from a genuinely local address, because
    /// the pipeline decides direction (and therefore which side is the
    /// "remote destination") from the machine's real address set. The
    /// first CI run fed 192.168.1.10, which is not local to the runner,
    /// so every frame read as inbound and the asserted destinations
    /// never appeared as remotes.</summary>
    private static string LocalIp() => NetworkInterface.GetAllNetworkInterfaces()
        .SelectMany(ni => ni.GetIPProperties().UnicastAddresses)
        .Select(ua => ua.Address)
        .First(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
        .ToString();

    /// <summary>The payload shape the SPA consumes (renderTraffic),
    /// built from the real aggregator — destinations come from
    /// TopDestinations, protocols from ProtocolShare, throughput from
    /// ThroughputSeries.</summary>
    private static object BuildTrafficPayload(LiveCaptureService capture) => new
    {
        running = true,
        series = new Dictionary<string, IReadOnlyList<double[]>>
        {
            ["tin"] = [.. capture.Aggregator.ThroughputSeries(60).Select(b => new[] { (double)b.Timestamp.ToUnixTimeSeconds(), (double)b.InBytes })],
            ["tout"] = [.. capture.Aggregator.ThroughputSeries(60).Select(b => new[] { (double)b.Timestamp.ToUnixTimeSeconds(), (double)b.OutBytes })]
        },
        protocols = capture.Aggregator.ProtocolShare().Select(p => new { label = p.Protocol.ToString(), value = (double)p.Packets }).ToArray(),
        destinations = capture.Aggregator.TopDestinations(10).Select(d => new { label = d.DestinationAddress, value = (double)d.Packets }).ToArray(),
        countries = Array.Empty<object>(),
        heat = new { labels = Array.Empty<string>(), values = Array.Empty<int[]>() }
    };

    [Fact]
    public async Task Fed_packets_reach_the_web_traffic_endpoint_and_the_sse_stream()
    {
        using var capture = new LiveCaptureService();
        var now = DateTimeOffset.UtcNow;
        var local = LocalIp();
        for (var i = 0; i < 12; i++)
            capture.IngestFrame(UdpFrame(local, "1.1.1.1"), LinkFrameKind.Ethernet, now);
        for (var i = 0; i < 6; i++)
            capture.IngestFrame(TcpFrame(local, "93.184.216.34"), LinkFrameKind.Ethernet, now);
        Assert.Equal(18, capture.Buffer.Count); // the pipeline really ingested them

        var port = FreePort();
        var server = new DashboardHttpServer(new DashboardServerOptions
        {
            Port = port,
            RequireToken = true,
            AccessToken = "testtoken123",
            Html = DashboardAssets.Html,
            SnapshotProvider = _ => Task.FromResult<object?>(new { traffic = BuildTrafficPayload(capture) }),
            TrafficProvider = _ => Task.FromResult<object?>(BuildTrafficPayload(capture))
        });
        server.Start();
        try
        {
            using var client = Client(port);

            // 1) The polled endpoint serves the fed traffic.
            var response = await client.GetAsync("api/traffic?t=testtoken123");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await response.Content.ReadAsStringAsync();
            Assert.Contains("1.1.1.1", json);
            Assert.Contains("93.184.216.34", json);

            // 2) An SSE subscriber receives a frame carrying the traffic
            // payload (the desktop host broadcasts on the inspector's
            // chart tick; the initial frame on connect already carries
            // the current snapshot).
            using var stream = await client.GetStreamAsync("events?t=testtoken123");
            var buffer = new byte[8192];
            var sb = new StringBuilder();
            using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!sb.ToString().Contains("1.1.1.1"))
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token);
                Assert.True(read > 0, "SSE stream closed before a traffic frame arrived");
                sb.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }
            Assert.Contains("\"traffic\"", sb.ToString());
            Assert.Contains("93.184.216.34", sb.ToString());
        }
        finally { await server.StopAsync(); }
    }

    // ── frame builders (same wire shapes as the other e2e tests) ───────

    private static byte[] Ethernet(byte[] payload, ushort etherType)
    {
        var frame = new byte[14 + payload.Length];
        frame[0] = 0x02; frame[5] = 0x02; frame[6] = 0x02; frame[11] = 0x01;
        frame[12] = (byte)(etherType >> 8); frame[13] = (byte)etherType;
        payload.CopyTo(frame, 14);
        return frame;
    }

    private static byte[] Ipv4(byte protocol, byte[] payload, string src, string dst)
    {
        var packet = new byte[20 + payload.Length];
        packet[0] = 0x45;
        packet[2] = (byte)(packet.Length >> 8); packet[3] = (byte)packet.Length;
        packet[5] = 0x01;
        packet[8] = 64;
        packet[9] = protocol;
        IPAddress.Parse(src).GetAddressBytes().CopyTo(packet, 12);
        IPAddress.Parse(dst).GetAddressBytes().CopyTo(packet, 16);
        payload.CopyTo(packet, 20);
        uint sum = 0;
        for (var i = 0; i + 1 < 20; i += 2) sum += (uint)((packet[i] << 8) | packet[i + 1]);
        while ((sum >> 16) != 0) sum = (sum & 0xFFFF) + (sum >> 16);
        var checksum = (ushort)~sum;
        packet[10] = (byte)(checksum >> 8); packet[11] = (byte)checksum;
        return packet;
    }

    private static byte[] UdpFrame(string src, string dst)
    {
        var segment = new byte[8 + 4];
        segment[0] = 0xC7; segment[1] = 0x38; // 51000
        segment[3] = 53;
        segment[4] = (byte)(segment.Length >> 8); segment[5] = (byte)segment.Length;
        return Ethernet(Ipv4(17, segment, src, dst), 0x0800);
    }

    private static byte[] TcpFrame(string src, string dst)
    {
        var segment = new byte[20];
        segment[0] = 0xC7; segment[1] = 0x39; // 51001
        segment[2] = 0x01; segment[3] = 0xBB; // 443
        segment[12] = 0x50;
        segment[13] = 0x18;
        segment[14] = 0x40;
        return Ethernet(Ipv4(6, segment, src, dst), 0x0800);
    }
}
