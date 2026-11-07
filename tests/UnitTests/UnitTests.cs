using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Scoring;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.Core.Time;
using NetworkDiagnostic.Core.Validation;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;
using Xunit;

namespace UnitTests;

public sealed class StatisticsTests
{
    [Fact]
    public void Median_HandlesEvenAndOddCounts()
    {
        Assert.Equal(5, Statistics.Median([5]));
        Assert.Equal(4.5, Statistics.Median([3, 6, 1, 8]));
        Assert.Null(Statistics.Median([]));
    }

    [Fact]
    public void Jitter_MatchesMeanAbsoluteConsecutiveDifference()
    {
        var jitter = Statistics.Jitter([10, 14, 11, 19]);
        Assert.NotNull(jitter);
        Assert.Equal((4 + 3 + 8) / 3.0, jitter.Value, 6);
        Assert.Null(Statistics.Jitter([42]));
    }

    [Fact]
    public void LossPercent_ComputesAndRounds()
    {
        Assert.Equal(25, Statistics.LossPercent(4, 3));
        Assert.Equal(0, Statistics.LossPercent(10, 10));
        Assert.Equal(0, Statistics.LossPercent(0, 0));
    }

    [Fact]
    public void Stability_IsClampedAndDecreasesWithLoss()
    {
        var clean = Statistics.StabilityPercent(0, 1, 20);
        var lossy = Statistics.StabilityPercent(30, 1, 20);
        Assert.InRange(clean, 0, 100);
        Assert.True(lossy < clean);
        Assert.Equal(0, Statistics.StabilityPercent(100, 500, 200));
    }
}

public sealed class QualityScoreTests
{
    private static PingResult Ping(double avgMs, double lossPercent) => new(
        "test", [], new PingStatistics("test", 10, (int)(10 - lossPercent / 10), lossPercent,
        avgMs, avgMs, avgMs, avgMs, 2, 1, EndpointFamily.IPv4), DateTimeOffset.UtcNow);

    [Fact]
    public void Score_StaysInRange_AndUsesOnlyAvailableMetrics()
    {
        var input = new SessionAnalysisInput([Ping(20, 0)], [], [], [], [], null, null, []);
        var (score, components) = new QualityScorer().Score(input, new ScoringWeights());
        Assert.InRange(score, 0, 100);
        Assert.All(components, c => Assert.InRange(c.Score, 0, 100));
        Assert.Equal(1, components.Sum(c => c.NormalizedWeight), 2);
        Assert.Equal(5, components.Count); // latency, loss, jitter, stability (jitter present) and connectivity
    }

    [Fact]
    public void Score_IsLowerWithHighLossAndLatency()
    {
        var good = new QualityScorer().Score(new SessionAnalysisInput([Ping(12, 0)], [], [], [], [], null, null, []), new ScoringWeights());
        var bad = new QualityScorer().Score(new SessionAnalysisInput([Ping(400, 25)], [], [], [], [], null, null, []), new ScoringWeights());
        Assert.True(bad.Score < good.Score);
    }

    [Fact]
    public void Score_WithoutAnyMeasurement_FallsBackToNeutral()
    {
        var (score, components) = new QualityScorer().Score(new SessionAnalysisInput([], [], [], [], [], null, null, []), new ScoringWeights());
        Assert.Equal(50, score);
        Assert.Empty(components);
    }
}

public sealed class InputValidatorTests
{
    [Theory]
    [InlineData("1.1.1.1", true)]
    [InlineData("example.com", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("", false)]
    [InlineData("in valid/", false)]
    public void ValidateHost_BehavesAsDocumented(string host, bool expected)
    {
        var (valid, _) = InputValidator.ValidateHost(host);
        Assert.Equal(expected, valid);
    }

    [Fact]
    public void ValidateSettings_EnforcesThresholdOrdering()
    {
        var bad = new AppSettings { LatencyWarningMs = 400, LatencyCriticalMs = 100 };
        Assert.False(InputValidator.ValidateSettings(bad).Valid);
        var good = new AppSettings();
        Assert.True(InputValidator.ValidateSettings(good).Valid);
    }
}

public sealed class TimeSeriesBufferTests
{
    [Fact]
    public void Buffer_RespectsCapacityAndIsThreadSafe()
    {
        // Sequential fill: capacity keeps the newest values in order.
        var buffer = new TimeSeriesBuffer(100);
        for (var i = 0; i < 1000; i++) buffer.Add(DateTimeOffset.UtcNow, i);
        var (times, values) = buffer.Snapshot();
        Assert.Equal(100, values.Length);
        Assert.Equal(999, values[^1]);
        Assert.Equal(100, times.Length);

        // Parallel stress: the buffer must never exceed capacity or corrupt state.
        var stress = new TimeSeriesBuffer(500);
        Parallel.For(0, 50_000, i => stress.Add(DateTimeOffset.UtcNow, i));
        Assert.Equal(500, stress.Count);
        var (parallelTimes, parallelValues) = stress.Snapshot();
        Assert.Equal(500, parallelValues.Length);
        Assert.All(parallelValues, v => Assert.InRange(v, 0, 49_999));
    }
}

public sealed class AnalyticsEngineTests
{
    private static PingResult LossyPing(string target, double loss, double avg) => new(
        target, [], new PingStatistics(target, 10, (int)(10 * (1 - loss / 100)), loss, avg, avg, avg, avg, 2, 1, EndpointFamily.IPv4),
        DateTimeOffset.UtcNow);

    [Fact]
    public void Engine_SeparatesEvidenceFromCause_AndAlwaysReturnsFindings()
    {
        var input = new SessionAnalysisInput([LossyPing("203.0.113.4", 20, 200)], [], [], [], [], null, null, []);
        var findings = new AnalyticsEngine().Analyze(input);
        Assert.Contains(findings, f => f.Title.Contains("Packet loss", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(findings, f => f.Title.Contains("latency", StringComparison.OrdinalIgnoreCase));
        Assert.All(findings, f =>
        {
            Assert.False(string.IsNullOrWhiteSpace(f.Evidence));
            Assert.False(string.IsNullOrWhiteSpace(f.PossibleCause));
            Assert.False(string.IsNullOrWhiteSpace(f.Recommendation));
            Assert.InRange(f.ConfidencePercent, 0, 100);
        });
    }

    [Fact]
    public void Engine_HealthyInput_ProducesHealthyFinding()
    {
        var findings = new AnalyticsEngine().Analyze(new SessionAnalysisInput([], [], [], [], [], null, null, []));
        Assert.Single(findings);
        Assert.Equal(EventSeverity.Healthy, findings[0].Severity);
    }

    [Fact]
    public void Engine_DetectsAllDnsFailureAndCertificateExpiry()
    {
        var dns = new DnsAnswer("example.com", "A", "1.1.1.1", false, 500, [], "DNS timeout after 2500 ms.", DateTimeOffset.UtcNow);
        var http = new HttpProbeResultModel("https://example.com", true, 1, 2, 3, 4, 100, 200, "OK", 10, "TLS 1.3",
            "CN=example.com", "CN=Test CA", DateTimeOffset.UtcNow.AddDays(-5), new Dictionary<string, string>(), null, DateTimeOffset.UtcNow);
        var findings = new AnalyticsEngine().Analyze(new SessionAnalysisInput([], [dns], [], [http], [], null, null, []));
        Assert.Contains(findings, f => f.Title.Contains("DNS"));
        Assert.Contains(findings, f => f.Title.Contains("expired"));
        Assert.Contains(findings, f => f.Severity == EventSeverity.Critical);
    }
}

public sealed class AlertRulesTests
{
    private static MonitorSampleModel Sample(bool internetUp = true, bool gatewayUp = true,
        double? latency = 20, double? loss = 0, double? jitter = 2, bool dnsOk = true, bool httpOk = true) =>
        new(DateTimeOffset.UtcNow, gatewayUp ? 2 : null, internetUp ? latency : null, loss, jitter,
            dnsOk ? 20 : null, httpOk ? 200 : null, gatewayUp, internetUp, dnsOk, httpOk);

    [Fact]
    public void InternetLoss_RaisesCriticalAlert_AndRestorationRaisesInfo()
    {
        var lost = AlertRules.Evaluate(Sample(internetUp: false), 150, 2, 30, previousInternetUp: true, previousGatewayUp: true, previousLossPercent: 0);
        Assert.Contains(lost, e => e.Severity == EventSeverity.Critical && e.Message.Contains("Internet connectivity lost"));
        var restored = AlertRules.Evaluate(Sample(), 150, 2, 30, previousInternetUp: false, previousGatewayUp: true, previousLossPercent: 100);
        Assert.Contains(restored, e => e.Severity == EventSeverity.Informational && e.Message.Contains("restored"));
    }

    [Fact]
    public void ThresholdCrossing_RaisesWarningOnlyOnce()
    {
        var crossing = AlertRules.Evaluate(Sample(latency: 400), 150, 2, 30, true, true, 0, previousLatencyMs: 100);
        Assert.Contains(crossing, e => e.Category == EventCategory.Latency);
        var stillHigh = AlertRules.Evaluate(Sample(latency: 420), 150, 2, 30, true, true, 0, previousLatencyMs: 400);
        // Latency stays above the threshold on consecutive samples: no duplicate crossing event is raised
        // because crossing detection is driven by the caller's transition logic; rules only report crossings.
        Assert.DoesNotContain(stillHigh, e => e.Category == EventCategory.Latency);
    }
}
