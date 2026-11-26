using System.Net;
using NetworkDiagnostic.Network;
using Xunit;

namespace NetworkDiagnostic.Tests;

/// <summary>
/// v2.6.0 GUI wiring (Phase 1 + Phase 3 item 3): the pure logic behind the
/// Inspector's new features — the extended packet-list filter (application
/// protocol criterion, text matching against AppInfo, conversation
/// criterion), the application summary shown in the new column, the
/// conversation→packet predicate, and the copy-details text builder.
/// </summary>
public sealed class InspectorGuiWiringTests
{
    private static readonly DnsInfo Dns = new(
        TransactionId: 0x1234, IsResponse: false, ResponseCode: 0, ResponseCodeName: "NoError",
        QueryName: "example.com", QueryType: 1, QueryTypeName: "A", Answers: []);

    private static readonly HttpInfo Http = new(
        IsResponse: false, Method: "GET", RequestUri: "/index.html",
        Host: "www.example.org", StatusCode: null, StatusLine: "GET /index.html HTTP/1.1");

    private static readonly TlsInfo Tls = new(
        IsClientHello: true, ServerName: "secure.example.net", LegacyVersion: "TLS 1.2",
        SupportedVersions: ["TLS 1.3", "TLS 1.2"], SelectedVersion: null, AlpnProtocols: ["h2"]);

    private static DecodedPacket Packet(
        AppProtocolInfo? app = null,
        TrafficProtocol protocol = TrafficProtocol.Https,
        string source = "192.168.1.10", string destination = "93.184.216.34",
        int? sourcePort = 51000, int? destinationPort = 443,
        IReadOnlyList<PacketField>? details = null) =>
        new(DateTimeOffset.UnixEpoch, source, destination, sourcePort, destinationPort, protocol, 60,
            IsOutbound: true, details ?? [], IPAddress.Parse(source), IPAddress.Parse(destination),
            AppInfo: app);

    private static DecodedPacket DnsPacket() => Packet(
        new AppProtocolInfo(AppProtocolKind.Dns, Dns, null, null),
        TrafficProtocol.Dns, destinationPort: 53);

    private static DecodedPacket HttpPacket() => Packet(
        new AppProtocolInfo(AppProtocolKind.Http, null, Http, null),
        TrafficProtocol.Http, destinationPort: 80);

    private static DecodedPacket TlsPacket() => Packet(
        new AppProtocolInfo(AppProtocolKind.Tls, null, null, Tls));

    // ---- AppProtocolDisplay ----

    [Fact]
    public void Summarize_DnsShowsQueryNameAndType()
    {
        Assert.Equal("DNS example.com A", AppProtocolDisplay.Summarize(DnsPacket()));
    }

    [Fact]
    public void Summarize_HttpShowsMethodAndHost()
    {
        Assert.Equal("HTTP GET www.example.org", AppProtocolDisplay.Summarize(HttpPacket()));
    }

    [Fact]
    public void Summarize_TlsShowsServerName()
    {
        Assert.Equal("TLS secure.example.net", AppProtocolDisplay.Summarize(TlsPacket()));
    }

    [Fact]
    public void Summarize_NoAppInfoIsEmpty()
    {
        Assert.Equal("", AppProtocolDisplay.Summarize(Packet()));
        Assert.Equal("", AppProtocolDisplay.Summarize((AppProtocolInfo?)null));
    }

    [Fact]
    public void Summarize_HttpResponseShowsStatusCode()
    {
        var response = Packet(new AppProtocolInfo(AppProtocolKind.Http, null,
            new HttpInfo(true, null, null, "www.example.org", 404, "HTTP/1.1 404 Not Found"), null),
            TrafficProtocol.Http, destinationPort: 80);
        Assert.Equal("HTTP 404", AppProtocolDisplay.Summarize(response));
    }

    // ---- PacketListFilter: app-protocol criterion (the chips) ----

    [Fact]
    public void AppProtocolCriterion_KeepsOnlyMatchingKind()
    {
        Assert.True(PacketListFilter.Matches(DnsPacket(), null, null, null, null, AppProtocolKind.Dns, null));
        Assert.False(PacketListFilter.Matches(TlsPacket(), null, null, null, null, AppProtocolKind.Dns, null));
        Assert.False(PacketListFilter.Matches(Packet(), null, null, null, null, AppProtocolKind.Dns, null));
        Assert.True(PacketListFilter.AnyActive(null, null, null, AppProtocolKind.Tls, null));
    }

    // ---- PacketListFilter: text criterion matches AppInfo ----

    [Fact]
    public void TextCriterion_MatchesDnsQueryName()
    {
        Assert.True(PacketListFilter.Matches(DnsPacket(), null, null, null, "example.com"));
        Assert.True(PacketListFilter.Matches(DnsPacket(), null, null, null, "EXAMPLE.COM"));
        Assert.False(PacketListFilter.Matches(DnsPacket(), null, null, null, "other.org"));
    }

    [Fact]
    public void TextCriterion_MatchesHttpHostAndMethod()
    {
        Assert.True(PacketListFilter.Matches(HttpPacket(), null, null, null, "www.example.org"));
        Assert.True(PacketListFilter.Matches(HttpPacket(), null, null, null, "index.html"));
        Assert.False(PacketListFilter.Matches(HttpPacket(), null, null, null, "example.com"));
    }

    [Fact]
    public void TextCriterion_MatchesTlsServerName()
    {
        Assert.True(PacketListFilter.Matches(TlsPacket(), null, null, null, "secure.example"));
        Assert.False(PacketListFilter.Matches(TlsPacket(), null, null, null, "example.com"));
    }

    [Fact]
    public void TextCriterion_StillMatchesAddresses()
    {
        Assert.True(PacketListFilter.Matches(Packet(), null, null, null, "192.168"));
        Assert.False(PacketListFilter.Matches(Packet(), null, null, null, "10.0.0"));
    }

    // ---- Conversation criterion ----

    [Fact]
    public void ConversationCriterion_MatchesBothDirectionsOnly()
    {
        var forward = Packet();
        var reply = Packet(source: "93.184.216.34", destination: "192.168.1.10",
            sourcePort: 443, destinationPort: 51000);
        var other = Packet(destinationPort: 8443);
        var key = ConversationKey.FromPacket(forward, out _);

        Assert.True(ConversationPacketFilter.Matches(key, forward));
        Assert.True(ConversationPacketFilter.Matches(key, reply));
        Assert.False(ConversationPacketFilter.Matches(key, other));
        Assert.True(PacketListFilter.Matches(reply, null, null, null, null, null, key));
        Assert.False(PacketListFilter.Matches(other, null, null, null, null, null, key));
        Assert.True(PacketListFilter.AnyActive(null, null, null, null, key));
    }

    [Fact]
    public void ExtendedAndLegacyCriteria_Compose()
    {
        // App chip + text + conversation must all pass together.
        var key = ConversationKey.FromPacket(TlsPacket(), out _);
        Assert.True(PacketListFilter.Matches(TlsPacket(), "chrome", null, "chrome", "secure", AppProtocolKind.Tls, key));
        Assert.False(PacketListFilter.Matches(TlsPacket(), "chrome", null, "chrome", "secure", AppProtocolKind.Dns, key));
        Assert.False(PacketListFilter.Matches(TlsPacket(), "chrome", null, "chrome", "nope", AppProtocolKind.Tls, key));
    }

    // ---- PacketDetailsText (copy-details) ----

    [Fact]
    public void DetailsText_ContainsSummaryProcessAppAndFields()
    {
        var packet = Packet(
            new AppProtocolInfo(AppProtocolKind.Dns, Dns, null, null),
            TrafficProtocol.Dns, destinationPort: 53,
            details: [new PacketField("Udp.Length", "45")]);
        var text = PacketDetailsText.Build(packet, "chrome");
        Assert.Contains("192.168.1.10:51000 -> 93.184.216.34:53", text, StringComparison.Ordinal);
        Assert.Contains("Process: chrome", text, StringComparison.Ordinal);
        Assert.Contains("Application: DNS example.com A", text, StringComparison.Ordinal);
        Assert.Contains("Udp.Length: 45", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DetailsText_UsesPacketProcessNameWhenNoAttributionGiven()
    {
        var packet = Packet() with { ProcessName = "firefox" };
        var text = PacketDetailsText.Build(packet, null);
        Assert.Contains("Process: firefox", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DetailsText_OmitsProcessAndAppLinesWhenAbsent()
    {
        var text = PacketDetailsText.Build(Packet(), null);
        Assert.DoesNotContain("Process:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Application:", text, StringComparison.Ordinal);
    }
}
