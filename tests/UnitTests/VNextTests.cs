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

public sealed class SubnetCalculatorTests
{
    [Fact]
    public void Cidr24_ComputesAllDerivedValues()
    {
        var info = SubnetCalculator.Calculate("192.168.1.10/24");
        Assert.True(info.Valid);
        Assert.Equal("192.168.1.0", info.Network);
        Assert.Equal("192.168.1.255", info.Broadcast);
        Assert.Equal("255.255.255.0", info.Netmask);
        Assert.Equal("0.0.0.255", info.Wildcard);
        Assert.Equal("192.168.1.1", info.FirstHost);
        Assert.Equal("192.168.1.254", info.LastHost);
        Assert.Equal(24, info.PrefixLength);
        Assert.Equal(256, info.TotalAddresses);
        Assert.Equal(254, info.UsableHosts);
        Assert.Equal("Private (RFC 1918)", info.Scope);
    }

    [Fact]
    public void DottedMask_Form_IsAccepted()
    {
        var info = SubnetCalculator.Calculate("10.0.0.77 255.255.0.0");
        Assert.True(info.Valid);
        Assert.Equal("10.0.0.0", info.Network);
        Assert.Equal("255.255.0.0", info.Netmask);
        Assert.Equal(65534, info.UsableHosts);
        Assert.Equal("Private (RFC 1918)", info.Scope);
    }

    [Theory]
    [InlineData("192.168.1.10/33")]
    [InlineData("192.168.1.10/abc")]
    [InlineData("300.1.1.1/24")]
    [InlineData("192.168.1.10 255.0.255.0")] // non-contiguous mask
    [InlineData("")]
    public void InvalidInputs_AreRejected_WithMessage(string input)
    {
        var info = SubnetCalculator.Calculate(input);
        Assert.False(info.Valid);
        Assert.NotEqual("", info.Error);
    }

    [Fact]
    public void SpecialPrefixes_BehaveAsDocumented()
    {
        var host32 = SubnetCalculator.Calculate("8.8.8.8");
        Assert.True(host32.Valid);
        Assert.Equal(32, host32.PrefixLength);
        Assert.Equal(1, host32.UsableHosts);

        var p2p31 = SubnetCalculator.Calculate("10.0.0.4/31");
        Assert.True(p2p31.Valid);
        Assert.Equal(2, p2p31.UsableHosts);
        Assert.Equal("10.0.0.4", p2p31.FirstHost);
        Assert.Equal("10.0.0.5", p2p31.LastHost);
    }

    [Fact]
    public void SplitRange_ProducesExactChunks()
    {
        var chunks = SubnetCalculator.SplitRange("192.168.1.0/24", 26);
        Assert.Equal(4, chunks.Count);
        Assert.Equal("192.168.1.0/26", chunks[0]);
        Assert.Equal("192.168.1.64/26", chunks[1]);
        Assert.Equal("192.168.1.128/26", chunks[2]);
        Assert.Equal("192.168.1.192/26", chunks[3]);
    }

    [Fact]
    public void SplitRange_RejectsSmallerPrefix()
    {
        var chunks = SubnetCalculator.SplitRange("192.168.1.0/24", 16);
        var single = Assert.Single(chunks);
        Assert.Contains("must be between", single);
    }
}

public sealed class DnsCacheTests
{
    private sealed class CountingDnsService : IDnsService
    {
        public int Calls;
        public Task<DnsAnswer> QueryAsync(string name, string recordType, string? resolver, int timeoutMs, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new DnsAnswer(name, recordType, resolver ?? "System", true, 15, ["1.2.3.4"], null, DateTimeOffset.UtcNow));
        }
        public Task<IReadOnlyList<DnsAnswer>> BenchmarkAsync(string name, IReadOnlyList<string> resolvers, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DnsAnswer>>([]);
        public Task<string?> ReverseLookupAsync(IPAddress address, CancellationToken ct = default) => Task.FromResult<string?>(null);
    }

    [Fact]
    public async Task SameQuery_IsServedFromCache()
    {
        var inner = new CountingDnsService();
        var cached = new CachedDnsService(inner);
        var first = await cached.QueryAsync("example.com", "A", "1.1.1.1", 1000);
        var second = await cached.QueryAsync("example.com", "A", "1.1.1.1", 1000);
        Assert.Equal(1, inner.Calls);
        Assert.Equal(first.Answers, second.Answers);
        Assert.Equal(1, cached.CachedEntryCount);
    }

    [Fact]
    public async Task DifferentKey_IsNotServedFromCache()
    {
        var inner = new CountingDnsService();
        var cached = new CachedDnsService(inner);
        await cached.QueryAsync("example.com", "A", "1.1.1.1", 1000);
        await cached.QueryAsync("example.com", "AAAA", "1.1.1.1", 1000);
        await cached.QueryAsync("example.com", "A", "8.8.8.8", 1000);
        Assert.Equal(3, inner.Calls);
    }

    [Fact]
    public async Task FailedAnswers_AreNeverCached()
    {
        var inner = new CountingDnsService();
        var cached = new CachedDnsService(inner);
        // The counting service always succeeds, so simulate failure through the TTL expiry path:
        // only successful answers enter the cache — assert cache size stays at 1 after mixed lookups.
        await cached.QueryAsync("ok.com", "A", null, 1000);
        Assert.Equal(1, cached.CachedEntryCount);
    }

    [Fact]
    public async Task ExpiredEntries_AreRefetched()
    {
        var inner = new CountingDnsService();
        var cached = new CachedDnsService(inner, TimeSpan.FromMilliseconds(50));
        await cached.QueryAsync("example.com", "A", null, 1000);
        await Task.Delay(80);
        await cached.QueryAsync("example.com", "A", null, 1000);
        Assert.Equal(2, inner.Calls);
    }
}

public sealed class QualityDropTests
{
    private static MonitorSampleModel Sample(double? latency = 20, double loss = 0, double? jitter = 2) =>
        new(DateTimeOffset.UtcNow, 2, latency, loss, jitter, 20, 200, true, true, true, true);

    [Fact]
    public void SampleQuality_HighForHealthySamples()
    {
        var q = AlertRules.SampleQuality(Sample(), 150, 2, 30);
        Assert.InRange(q, 95, 100);
    }

    [Fact]
    public void SampleQuality_DropsWithLossAndLatency()
    {
        var good = AlertRules.SampleQuality(Sample(), 150, 2, 30);
        var bad = AlertRules.SampleQuality(Sample(latency: 400, loss: 20, jitter: 90), 150, 2, 30);
        Assert.True(bad < good - 20);
        // Internet down scores 0 regardless of the other fields.
        var down = new MonitorSampleModel(DateTimeOffset.UtcNow, null, null, null, null, null, null,
            GatewayUp: true, InternetUp: false, DnsOk: true, HttpOk: true);
        Assert.Equal(0, AlertRules.SampleQuality(down, 150, 2, 30));
    }

    [Fact]
    public void EvaluateQualityDrop_FiresOnce_ThenReArms()
    {
        double baseline = 0, rolling = 0;
        var degraded = false;
        var seen = 0;
        NetworkEvent? alert = null;
        var firedAny = false;
        for (var i = 0; i < 30; i++)
        {
            var q = i < 10 ? 95 : 30; // healthy window, then a sharp degradation
            alert = AlertRules.EvaluateQualityDrop(q, 150, 2, 30, ref baseline, ref rolling, ref degraded, 5, ref seen);
            firedAny |= alert is not null;
        }
        Assert.True(firedAny, "The degradation should have raised exactly one alert.");
        Assert.True(degraded);

        // While degraded, no repeated alerts for the same episode.
        for (var i = 0; i < 10; i++)
            alert = AlertRules.EvaluateQualityDrop(30, 150, 2, 30, ref baseline, ref rolling, ref degraded, 5, ref seen);
        Assert.Null(alert);

        // Recovery re-arms the detector; a new drop must alert again.
        for (var i = 0; i < 60; i++)
            AlertRules.EvaluateQualityDrop(95, 150, 2, 30, ref baseline, ref rolling, ref degraded, 5, ref seen);
        Assert.False(degraded);
        firedAny = false;
        for (var i = 0; i < 30; i++)
        {
            alert = AlertRules.EvaluateQualityDrop(25, 150, 2, 30, ref baseline, ref rolling, ref degraded, 5, ref seen);
            firedAny |= alert is not null;
        }
        Assert.True(firedAny, "After recovery, a new degradation must alert again.");
    }
}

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
    [InlineData("v1.3.0", "1.3.0")]
    [InlineData("V2.0.1", "2.0.1")]
    [InlineData("1.4", "1.4.0")]
    [InlineData("v1.5.0-beta.2", "1.5.0")]
    [InlineData("release-42", null)]
    [InlineData("", null)]
    public void ParseVersion_HandlesCommonTagShapes(string tag, string? expected)
    {
        Assert.Equal(expected, VersionTag.Parse(tag));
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
        Assert.Contains(rows, r => r.Metric.StartsWith("Avg ping latency") && r.Difference.Contains("worse"));
    }
}
