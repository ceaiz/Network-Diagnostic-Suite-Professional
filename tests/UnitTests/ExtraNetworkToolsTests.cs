using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>v1.9.0 tools: Wake-on-LAN packet building, NTP offset math,
/// NAT/CGNAT classification and Wi-Fi channel advice.</summary>
public sealed class ExtraNetworkToolsTests
{
    [Fact]
    public void Magic_packet_layout_is_correct()
    {
        Assert.True(WakeOnLanService.TryParseMac("00:1A:11:22:33:44", out var mac));
        var packet = WakeOnLanService.BuildMagicPacket(mac);
        Assert.Equal(102, packet.Length);
        Assert.All(packet.Take(6), b => Assert.Equal(0xFF, b));
        for (var repeat = 0; repeat < 16; repeat++)
            Assert.Equal(mac, packet.Skip(6 + repeat * 6).Take(6).ToArray());
    }

    [Theory]
    [InlineData("00:1A:11:22:33:44", true)]
    [InlineData("00-1A-11-22-33-44", true)]
    [InlineData("001A11223344", true)]
    [InlineData("00:1A:11:22:33", false)]
    [InlineData("ZZ:1A:11:22:33:44", false)]
    [InlineData("", false)]
    public void Mac_parsing_accepts_common_forms(string text, bool expected) =>
        Assert.Equal(expected, WakeOnLanService.TryParseMac(text, out _));

    [Fact]
    public void Ntp_offset_uses_the_standard_formula()
    {
        var t0 = new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
        // Server clock is exactly 2 s ahead; network delay 100 ms each way.
        var request = NtpService.BuildRequest(t0);
        Assert.Equal(48, request.Length);
        // Build a server response: originate = request transmit, receive = t0+2.1s, transmit = t0+2.2s.
        var response = new byte[48];
        response[0] = 0x24; // LI=0, version=4, mode=4 (server)
        Array.Copy(request, 40, response, 24, 8); // originate timestamp echoes the request
        WriteTs(response, 32, t0.AddSeconds(2.1));
        WriteTs(response, 40, t0.AddSeconds(2.2));
        var result = NtpService.ParseResponse("test", response, t0, t0.AddSeconds(0.3));
        Assert.Equal(2000, result.OffsetMs, precision: 0);
        Assert.Equal(200, result.RoundTripMs, precision: 0);
    }

    private static void WriteTs(byte[] buffer, int offset, DateTimeOffset time)
    {
        var elapsed = time - new DateTimeOffset(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var seconds = (uint)elapsed.TotalSeconds;
        var fraction = (uint)((elapsed.TotalSeconds - seconds) * 4294967296.0);
        buffer[offset] = (byte)(seconds >> 24); buffer[offset + 1] = (byte)(seconds >> 16);
        buffer[offset + 2] = (byte)(seconds >> 8); buffer[offset + 3] = (byte)seconds;
        buffer[offset + 4] = (byte)(fraction >> 24); buffer[offset + 5] = (byte)(fraction >> 16);
        buffer[offset + 6] = (byte)(fraction >> 8); buffer[offset + 7] = (byte)fraction;
    }

    [Theory]
    [InlineData(new[] { "8.8.8.8" }, NatKind.Direct)]
    [InlineData(new[] { "192.168.1.1", "8.8.8.8" }, NatKind.SingleNat)]
    [InlineData(new[] { "192.168.1.1", "10.0.0.1", "8.8.8.8" }, NatKind.DoubleNat)]
    [InlineData(new[] { "192.168.1.1", "100.64.1.1", "8.8.8.8" }, NatKind.Cgnat)]
    [InlineData(new string?[] { null, null }, NatKind.Unknown)]
    public void Nat_classification(string?[] hops, NatKind expected) =>
        Assert.Equal(expected, NatAnalyzer.Classify(hops, "203.0.113.7").Kind);

    [Fact]
    public void Channel_advisor_prefers_the_empty_non_overlapping_channel()
    {
        var networks = new List<WiFiSurveyNetwork>
        {
            new("A", "00:11:22:33:44:01", 1, "2.4 GHz", 90, "", null),
            new("B", "00:11:22:33:44:02", 1, "2.4 GHz", 80, "", null),
            new("C", "00:11:22:33:44:03", 6, "2.4 GHz", 70, "", null),
            new("D", "00:11:22:33:44:04", 36, "5 GHz", 60, "", null)
        };
        var advice = WiFiChannelAdvisor.Advise(networks);
        var a24 = advice.Single(a => a.Band == "2.4 GHz");
        Assert.Equal(11, a24.Channel); // 1 and 6 are busy; 11 is empty
        var a5 = advice.Single(a => a.Band == "5 GHz");
        Assert.NotEqual(36, a5.Channel);
    }
}
