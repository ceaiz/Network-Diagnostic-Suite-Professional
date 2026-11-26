using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Scoring;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.7.0 Phase 2 (Chunk E1): pure parts of the global network health bar —
/// the score→band mapping, the scorer-input builder over live engine samples
/// / multi-target tracker snapshots, the end-to-end score through the real
/// <see cref="QualityScorer"/> (no second formula), and the low-resource
/// refresh-interval policy. All data is fabricated; no network, no UI.
/// </summary>
public sealed class NetworkHealthTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private static MonitorSampleModel Sample(int seconds, double? internetMs = 20,
        double? loss = 0, double? jitter = 2, bool internetUp = true) => new(
            T0.AddSeconds(seconds), GatewayMs: 1, InternetMs: internetMs,
            LossPercent: loss, JitterMs: jitter, DnsMs: 15, HttpMs: 40,
            GatewayUp: true, InternetUp: internetUp, DnsOk: true, HttpOk: true);

    private static TargetStatusSnapshot Snapshot(string name, TargetStatus status,
        double? latencyMs, int seconds = 0, bool probed = true) => new(
            name, name + ".example.com", "core", status, latencyMs,
            probed ? T0.AddSeconds(seconds) : null, status == TargetStatus.Down ? 3 : 0);

    // ---- Band mapping ----------------------------------------------------

    [Theory]
    [InlineData(100, HealthBand.Excellent)]
    [InlineData(85, HealthBand.Excellent)]
    [InlineData(84, HealthBand.Good)]
    [InlineData(70, HealthBand.Good)]
    [InlineData(69, HealthBand.Degraded)]
    [InlineData(50, HealthBand.Degraded)]
    [InlineData(49, HealthBand.Poor)]
    [InlineData(0, HealthBand.Poor)]
    public void BandMapping_FollowsTheDocumentedBands(int score, HealthBand expected) =>
        Assert.Equal(expected, HealthBandMapping.ForScore(score));

    [Fact]
    public void BandMapping_NullScoreIsNoData() =>
        Assert.Equal(HealthBand.NoData, HealthBandMapping.ForScore(null));

    [Theory]
    [InlineData(140, HealthBand.Excellent)]
    [InlineData(-5, HealthBand.Poor)]
    public void BandMapping_ClampsOutOfRangeScores(int score, HealthBand expected) =>
        Assert.Equal(expected, HealthBandMapping.ForScore(score));

    // ---- Input building --------------------------------------------------

    [Fact]
    public void Build_NoSignalsAtAll_ReturnsNull()
    {
        Assert.Null(NetworkHealthInputBuilder.Build([], []));
        // Tracker rows that were never probed carry no information.
        Assert.Null(NetworkHealthInputBuilder.Build([],
            [Snapshot("web", TargetStatus.Unknown, null, probed: false)]));
    }

    [Fact]
    public void Build_EngineSamplesAreUsedVerbatim()
    {
        var samples = new[] { Sample(0), Sample(5), Sample(10) };
        var input = NetworkHealthInputBuilder.Build(samples, []);
        Assert.NotNull(input);
        Assert.Equal(samples, input.MonitorSamples);
        Assert.Empty(input.PingResults);
        Assert.Empty(input.DnsResults);
    }

    [Fact]
    public void Build_EngineSamplesWinOverTrackerSnapshots()
    {
        var samples = new[] { Sample(0) };
        var input = NetworkHealthInputBuilder.Build(samples,
            [Snapshot("web", TargetStatus.Down, null, seconds: 30)]);
        Assert.NotNull(input);
        Assert.Equal(samples, input.MonitorSamples);
    }

    [Fact]
    public void Build_EngineWindowKeepsOnlyTheNewestSamples()
    {
        var samples = Enumerable.Range(0, NetworkHealthInputBuilder.MaxEngineSamples + 25)
            .Select(i => Sample(i)).ToList();
        var input = NetworkHealthInputBuilder.Build(samples, []);
        Assert.NotNull(input);
        Assert.Equal(NetworkHealthInputBuilder.MaxEngineSamples, input.MonitorSamples.Count);
        Assert.Equal(samples[^1], input.MonitorSamples[^1]);
        Assert.Equal(samples[25], input.MonitorSamples[0]);
    }

    [Fact]
    public void Build_TrackerFallback_ConvertsSnapshotsInTimeOrder()
    {
        var input = NetworkHealthInputBuilder.Build([],
        [
            Snapshot("b", TargetStatus.Ok, 30, seconds: 20),
            Snapshot("a", TargetStatus.Down, null, seconds: 10),
            Snapshot("never", TargetStatus.Unknown, null, probed: false)
        ]);
        Assert.NotNull(input);
        Assert.Equal(2, input.MonitorSamples.Count);
        // Oldest first: the down target (t+10) precedes the ok one (t+20).
        Assert.False(input.MonitorSamples[0].InternetUp);
        Assert.Null(input.MonitorSamples[0].InternetMs);
        Assert.True(input.MonitorSamples[1].InternetUp);
        Assert.Equal(30, input.MonitorSamples[1].InternetMs);
    }

    [Fact]
    public void ToSample_MapsStatusAndLatencyOnly()
    {
        var sample = NetworkHealthInputBuilder.ToSample(
            Snapshot("web", TargetStatus.Warning, 250, seconds: 7));
        Assert.Equal(T0.AddSeconds(7), sample.Timestamp);
        Assert.Equal(250, sample.InternetMs);
        Assert.True(sample.InternetUp); // Warning is still up.
        Assert.Null(sample.LossPercent);
        Assert.Null(sample.JitterMs);
        Assert.Null(sample.DnsMs);
        Assert.Null(sample.HttpMs);
    }

    // ---- End-to-end through the real scorer ------------------------------

    [Fact]
    public void Score_HealthyEngineSamples_BandIsExcellent()
    {
        var input = NetworkHealthInputBuilder.Build(
            [Sample(0), Sample(5), Sample(10)], [])!;
        var (score, _) = new QualityScorer().Score(input, new ScoringWeights());
        Assert.True(score >= 85, $"Expected an excellent score, got {score}.");
        Assert.Equal(HealthBand.Excellent, HealthBandMapping.ForScore(score));
    }

    [Fact]
    public void Score_AllTargetsDown_BandIsPoor()
    {
        var input = NetworkHealthInputBuilder.Build([],
        [
            Snapshot("a", TargetStatus.Down, null, seconds: 0),
            Snapshot("b", TargetStatus.Down, null, seconds: 5)
        ])!;
        var (score, _) = new QualityScorer().Score(input, new ScoringWeights());
        Assert.Equal(0, score); // connectivity 0%, no latency data at all
        Assert.Equal(HealthBand.Poor, HealthBandMapping.ForScore(score));
    }

    // ---- Low-resource policy ----------------------------------------------

    [Fact]
    public void LowResourcePolicy_Off_KeepsTheNormalInterval() =>
        Assert.Equal(TimeSpan.FromMilliseconds(500),
            LowResourcePolicy.ScaleRefreshInterval(TimeSpan.FromMilliseconds(500), false));

    [Theory]
    [InlineData(500, 1500)]
    [InlineData(1000, 3000)]
    public void LowResourcePolicy_On_TriplesTheInterval(int normalMs, int expectedMs) =>
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs),
            LowResourcePolicy.ScaleRefreshInterval(TimeSpan.FromMilliseconds(normalMs), true));

    [Fact]
    public void AppSettings_LowResourceMode_DefaultsToOff() =>
        Assert.False(new AppSettings().LowResourceMode);
}
