using System.Net;
using System.Reflection;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.5.0 Phase 0 (round 2) regression tests for the Network capture stack:
/// unbounded-collection growth in the aggregator and the reverse-DNS cache,
/// and the GeoIP downloader's classified failure kinds (the UI maps these to
/// plain localized messages; raw exception text must not leak through).
/// </summary>
public sealed class TrafficAggregatorGrowthTests
{
    private static DecodedPacket PacketAt(DateTimeOffset ts, int length = 100) => new(
        ts, "192.168.1.10", "8.8.8.8", 1000, 443, TrafficProtocol.Https, length, true, [],
        IPAddress.Parse("192.168.1.10"), IPAddress.Parse("8.8.8.8"));

    [Fact]
    public void PerSecondBuckets_ArePrunedToRetentionWindow()
    {
        var t0 = new DateTimeOffset(2026, 11, 24, 0, 0, 0, TimeSpan.Zero);
        var now = t0;
        var aggregator = new TrafficAggregator(() => now);
        // One packet per second for 3,700 seconds — beyond the 3,600 s
        // retention window. Without pruning the dictionary would hold all
        // 3,700 buckets forever (the v2.5 audit finding).
        for (var i = 0; i < 3700; i++)
        {
            now = t0.AddSeconds(i);
            aggregator.Observe(PacketAt(now), "proc");
        }

        var field = typeof(TrafficAggregator).GetField("_perSecond", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        var buckets = (System.Collections.IDictionary)field.GetValue(aggregator)!;
        Assert.True(buckets.Count <= 3601, $"expected ≤3601 retained buckets, found {buckets.Count}");
        Assert.False(buckets.Contains(t0.ToUnixTimeSeconds()), "the oldest bucket must have been pruned");

        // …and recent buckets still serve the throughput series.
        var series = aggregator.ThroughputSeries(60);
        Assert.Equal(100, series[^1].OutBytes);
    }
}

public sealed class DestinationEnricherCacheTests
{
    [Fact]
    public async Task ReverseDnsCache_IsBounded()
    {
        var calls = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        var enricher = new DestinationEnricher(null, (ip, _) =>
        {
            calls.AddOrUpdate(ip.ToString(), 1, static (_, c) => c + 1);
            return Task.FromResult<string?>("host.example");
        });

        static DestinationRow RowFor(int i) => new(
            $"11.{(i >> 16) & 0xFF}.{(i >> 8) & 0xFF}.{i & 0xFF}",
            IPAddress.Parse($"11.{(i >> 16) & 0xFF}.{(i >> 8) & 0xFF}.{i & 0xFF}"), 100, 1);

        var first = RowFor(1);
        await enricher.EnrichAsync(first);
        await enricher.EnrichAsync(first); // cached: no second DNS call
        Assert.Equal(1, calls[first.DestinationAddress]);

        // Push well past the 4,096-entry cap with distinct public IPs.
        for (var i = 2; i < 4200; i++)
        {
            await enricher.EnrichAsync(RowFor(i));
        }

        // The cap cleared the cache, so the first address is looked up again.
        await enricher.EnrichAsync(first);
        Assert.Equal(2, calls[first.DestinationAddress]);
    }
}

public sealed class GeoIpUpdaterFailureKindTests
{
    private sealed class StubHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { RequestMessage = request });
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("name or service not known");
    }

    private static readonly Func<DateTimeOffset> Clock = () => new DateTimeOffset(2026, 11, 24, 0, 0, 0, TimeSpan.Zero);

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ndsp-geoip-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task AllMonths404_ClassifiesDatabaseNotFound()
    {
        using var http = new HttpClient(new StubHandler(HttpStatusCode.NotFound));
        var updater = new GeoIpDatabaseUpdater(http, Clock);
        var ok = await updater.EnsureDatabasesAsync(TempDir());
        Assert.False(ok);
        Assert.Equal(GeoIpDownloadFailureKind.DatabaseNotFound, updater.FailureKind);
    }

    [Fact]
    public async Task Http500_ClassifiesHttpError()
    {
        using var http = new HttpClient(new StubHandler(HttpStatusCode.InternalServerError));
        var updater = new GeoIpDatabaseUpdater(http, Clock);
        var ok = await updater.EnsureDatabasesAsync(TempDir());
        Assert.False(ok);
        Assert.Equal(GeoIpDownloadFailureKind.HttpError, updater.FailureKind);
    }

    [Fact]
    public async Task TransportFailure_ClassifiesNetworkError()
    {
        using var http = new HttpClient(new ThrowingHandler());
        var updater = new GeoIpDatabaseUpdater(http, Clock);
        var ok = await updater.EnsureDatabasesAsync(TempDir());
        Assert.False(ok);
        Assert.Equal(GeoIpDownloadFailureKind.NetworkError, updater.FailureKind);
    }
}
