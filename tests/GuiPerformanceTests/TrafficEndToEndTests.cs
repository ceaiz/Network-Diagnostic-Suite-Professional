using System.IO;
using System.Net;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Network;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v2.7.1 (hotfix Phase 1, item 5) — end-to-end Traffic test at the
/// composed-app level: the Inspector view-model and capture service come
/// from the REAL composition (AppServices), synthetic frames enter
/// through the real pipeline entry point (LiveCaptureService.IngestFrame:
/// decode → attribution → buffer → aggregator), the view-model's real
/// packet-refresh runs, and the Inspector's list model must end up
/// NON-EMPTY with the chart data (aggregator snapshots) carrying the
/// same traffic. This is the exact chain that was dead in v2.7.0 while
/// every pre-existing test stayed green.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class TrafficEndToEndTests
{
    [Fact]
    public async Task SyntheticFrames_FlowThroughRealPipeline_IntoInspectorListModel()
    {
        await StaAppHost.RunAsync(() =>
        {
            var appData = Path.Combine(Path.GetTempPath(), "ndsp-traffic-e2e-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(appData);
            using var provider = AppServices.BuildServiceProvider(appData);
            var capture = provider.GetRequiredService<LiveCaptureService>();
            var vm = provider.GetRequiredService<TrafficInspectorViewModel>();

            var now = DateTimeOffset.UtcNow;
            for (var i = 0; i < 12; i++)
                capture.IngestFrame(UdpFrame("192.168.1.10", "1.1.1.1"), LinkFrameKind.Ethernet, now);
            for (var i = 0; i < 6; i++)
                capture.IngestFrame(TcpFrame("192.168.1.10", "93.184.216.34"), LinkFrameKind.Ethernet, now);

            // Pipeline end: buffer + aggregator (what the charts render).
            Assert.Equal(18, capture.Buffer.Count);
            Assert.NotEmpty(capture.Aggregator.ProtocolShare());
            Assert.NotEmpty(capture.Aggregator.TopDestinations(10));
            Assert.NotEmpty(capture.Aggregator.ThroughputSeries(60));

            // The Inspector's own refresh (the per-tick list update) must
            // surface the packets in the list model the page binds to.
            var refresh = typeof(TrafficInspectorViewModel).GetMethod(
                "RefreshPackets", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(refresh);
            refresh.Invoke(vm, null);
            Assert.NotEmpty(vm.Packets);
            Assert.Contains(vm.Packets, row => row.DestinationText.Contains("1.1.1.1"));
            Assert.Contains(vm.Packets, row => row.DestinationText.Contains("93.184.216.34"));
            return Task.CompletedTask;
        });
    }

    // ── frame builders (same wire shapes as the UnitTests e2e) ─────────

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
