using System.Net;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Utils;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

public sealed class WiFiBandTests
{
    [Theory]
    [InlineData(2412, 1)]
    [InlineData(2437, 6)]
    [InlineData(2462, 11)]
    [InlineData(2484, 14)]
    [InlineData(5180, 36)]
    [InlineData(5500, 100)]
    [InlineData(5955, 1)]
    [InlineData(6115, 33)]
    public void FrequencyToChannel_MapsKnownValues(int frequencyMHz, int expectedChannel)
    {
        Assert.Equal(expectedChannel, WiFiAnalyzerService.FrequencyToChannel(frequencyMHz));
    }

    [Theory]
    [InlineData(2437, "2.4 GHz")]
    [InlineData(5180, "5 GHz")]
    [InlineData(6115, "6 GHz")]
    public void BandOf_ClassifiesBands(int frequencyMHz, string expected)
    {
        Assert.Equal(expected, WiFiAnalyzerService.BandOf(frequencyMHz));
    }
}

public sealed class UpdateVersionTests
{
    [Theory]
    [InlineData("v1.3.0", 1, 3, 0)]
    [InlineData("V2.0.1", 2, 0, 1)]
    [InlineData("1.4", 1, 4, 0)]
    [InlineData("v1.5.0-beta.2", 1, 5, 0)]
    [InlineData("release-42", 42, 0, 0)]
    public void TryParse_ExtractsFirstNumericTriple(string tag, int major, int minor, int build)
    {
        Assert.True(VersionTag.TryParse(tag, out var version));
        Assert.Equal(new Version(major, minor, build), version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TryParse_RejectsBlankTags(string? tag) =>
        Assert.False(VersionTag.TryParse(tag, out _));

    [Fact]
    public void IsNewer_ComparesAgainstCurrentVersion()
    {
        Assert.True(VersionTag.IsNewer("v1.5.0", new Version(1, 4, 0)));
        Assert.False(VersionTag.IsNewer("v1.4.0", new Version(1, 4, 0)));
        Assert.False(VersionTag.IsNewer("not-a-release", new Version(1, 4, 0)));
    }
}

public sealed class ComparisonBuilderTests
{
    [Fact]
    public void BuildComparison_ProducesMetricRows_InStableOrder()
    {
        var pingA = new PingResult("1.1.1.1", [], new PingStatistics("1.1.1.1", 4, 4, 0, 10, 12, 11, 11, 2, 1, EndpointFamily.IPv4), DateTimeOffset.UtcNow);
        var pingB = new PingResult("1.1.1.1", [], new PingStatistics("1.1.1.1", 4, 2, 50, 30, 40, 35, 35, 9, 3, EndpointFamily.IPv4), DateTimeOffset.UtcNow);
        var sessionA = new DiagnosticSession(1, "A", "diagnostic", DateTimeOffset.UtcNow, null, null, 90);
        var sessionB = new DiagnosticSession(2, "B", "diagnostic", DateTimeOffset.UtcNow, null, null, 60);
        var detailA = new SessionDetail(sessionA, [pingA], [], [], [], [], [], null, null, [], [], null);
        var detailB = new SessionDetail(sessionB, [pingB], [], [], [], [], [], null, null, [], [], null);

        var rows = SessionComparer.Compare(detailA, detailB).ToList();
        Assert.True(rows.Count >= 10);
        Assert.Equal("Quality score", rows[0].Metric);
        Assert.Equal("90", rows[0].ValueA);
        Assert.Equal("60", rows[0].ValueB);
        Assert.Equal("-30", rows[0].Difference);
        Assert.Contains(rows, r => r.Metric.StartsWith("Avg ping latency", StringComparison.Ordinal) && r.Difference.Contains("worse"));
    }
}
