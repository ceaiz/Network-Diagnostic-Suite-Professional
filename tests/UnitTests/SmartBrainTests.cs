using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Repositories;
using NetworkDiagnostic.Monitoring;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.6.0 (Phase 2, smart brain): baselines, anomaly detection, root-cause
/// hints, template-based history Q&amp;A (EN + FA) and the monitoring seams.
/// All deterministic: fixed clocks, seeded in-memory/DB fixtures, no network.
/// </summary>
internal static class SmartBrainFixtures
{
    public static readonly DateTimeOffset WindowStart = new(2026, 11, 20, 0, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset WindowEnd = new(2026, 11, 27, 0, 0, 0, TimeSpan.Zero);

    public static BaselineStats Stats(BaselineMetric metric, double mean, double stdDev, int count = 100) =>
        BaselineCalculator.FromMoments("internet", metric, count, mean * count,
            count * ((stdDev * stdDev) + (mean * mean)), WindowStart, WindowEnd, minSamples: 30);

    public static TargetBaseline Baseline(params (BaselineMetric Metric, double Mean, double StdDev)[] metrics) =>
        new("internet",
            metrics.ToDictionary(m => m.Metric, m => Stats(m.Metric, m.Mean, m.StdDev)),
            WindowStart, WindowEnd);

    public static AnomalySample Sample(DateTimeOffset ts, double? latency = null, double? jitter = null,
        double? loss = null, double? dns = null, double? download = null) =>
        new("internet", ts, latency, jitter, loss, dns, download);
}

public sealed class SmartBrainBaselineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FromValues_ComputesMeanStdDevExactP95AndCount()
    {
        var stats = BaselineCalculator.FromValues("t", BaselineMetric.LatencyMs, [10, 20, 30, 40],
            SmartBrainFixtures.WindowStart, SmartBrainFixtures.WindowEnd, minSamples: 4);
        Assert.Equal(25, stats.Mean, precision: 10);
        Assert.Equal(Math.Sqrt(125), stats.StdDev, precision: 10);
        Assert.Equal(40, stats.P95, precision: 10);
        Assert.Equal(4, stats.SampleCount);
        Assert.True(stats.IsSufficient);
    }

    [Fact]
    public void FromMoments_MatchesFromValues_ForMeanAndStdDev()
    {
        double[] values = [5, 15, 25, 35, 45];
        var sum = values.Sum();
        var sumSq = values.Sum(v => v * v);
        var fromMoments = BaselineCalculator.FromMoments("t", BaselineMetric.LatencyMs, values.Length, sum, sumSq,
            SmartBrainFixtures.WindowStart, SmartBrainFixtures.WindowEnd, minSamples: 5);
        var fromValues = BaselineCalculator.FromValues("t", BaselineMetric.LatencyMs, values,
            SmartBrainFixtures.WindowStart, SmartBrainFixtures.WindowEnd, minSamples: 5);
        Assert.Equal(fromValues.Mean, fromMoments.Mean, precision: 10);
        Assert.Equal(fromValues.StdDev, fromMoments.StdDev, precision: 10);
        // Moments path p95 is the documented normal approximation, not the exact rank.
        Assert.Equal(fromMoments.Mean + (1.645 * fromMoments.StdDev), fromMoments.P95, precision: 10);
    }

    [Fact]
    public void InsufficientHistory_IsMarkedAndProducesNoAnomalies()
    {
        var stats = BaselineCalculator.FromValues("internet", BaselineMetric.LatencyMs,
            [10, 11, 9, 10, 12], SmartBrainFixtures.WindowStart, SmartBrainFixtures.WindowEnd, minSamples: 30);
        Assert.False(stats.IsSufficient);
        var baseline = new TargetBaseline("internet",
            new Dictionary<BaselineMetric, BaselineStats> { [BaselineMetric.LatencyMs] = stats },
            SmartBrainFixtures.WindowStart, SmartBrainFixtures.WindowEnd);
        var detector = new AnomalyDetector();
        for (var i = 0; i < 5; i++)
            Assert.Empty(detector.Evaluate(SmartBrainFixtures.Sample(T0.AddMinutes(i), latency: 5000), baseline));
    }

    [Fact]
    public void EmptyValues_ProduceZeroInsufficientStats()
    {
        var stats = BaselineCalculator.FromValues("t", BaselineMetric.JitterMs, [],
            SmartBrainFixtures.WindowStart, SmartBrainFixtures.WindowEnd);
        Assert.Equal(0, stats.SampleCount);
        Assert.False(stats.IsSufficient);
    }

    private sealed class CountingSource : IBaselineSource
    {
        public int Calls;
        public Task<IReadOnlyList<TargetBaseline>> GetBaselinesAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc,
            int minSamples, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<TargetBaseline>>(
                [SmartBrainFixtures.Baseline((BaselineMetric.LatencyMs, 20, 5))]);
        }
    }

    [Fact]
    public async Task CachedProvider_LearnsOncePerRefreshInterval_AndMissesUnknownTargets()
    {
        var source = new CountingSource();
        var now = T0;
        var provider = new CachedBaselineProvider(source,
            new BaselineOptions { WindowDays = 7, MinSamples = 30, RefreshInterval = TimeSpan.FromMinutes(15) },
            clock: () => now);
        Assert.NotNull(await provider.GetBaselineAsync("internet"));
        Assert.NotNull(await provider.GetBaselineAsync("INTERNET")); // case-insensitive
        Assert.Equal(1, source.Calls);
        Assert.Null(await provider.GetBaselineAsync("no-such-target"));
        Assert.Equal(1, source.Calls);
        now = now.AddMinutes(16);
        Assert.NotNull(await provider.GetBaselineAsync("internet"));
        Assert.Equal(2, source.Calls);
    }

    private sealed class FlakySource : IBaselineSource
    {
        public int Calls;
        public bool Fail;
        public Task<IReadOnlyList<TargetBaseline>> GetBaselinesAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc,
            int minSamples, CancellationToken ct = default)
        {
            Calls++;
            if (Fail) throw new InvalidOperationException("database is locked");
            return Task.FromResult<IReadOnlyList<TargetBaseline>>(
                [SmartBrainFixtures.Baseline((BaselineMetric.LatencyMs, 20, 5))]);
        }
    }

    [Fact]
    public async Task CachedProvider_FailedLearn_BacksOffForOneRefreshInterval()
    {
        // v2.9.0 (Part C, finding 11): a failing source used to be
        // re-queried on EVERY lookup — the engines call this per sample,
        // so a DB outage became a continuous stream of failing learns.
        var source = new FlakySource();
        var now = T0;
        var provider = new CachedBaselineProvider(source,
            new BaselineOptions { WindowDays = 7, MinSamples = 30, RefreshInterval = TimeSpan.FromMinutes(15) },
            clock: () => now);
        Assert.NotNull(await provider.GetBaselineAsync("internet"));
        Assert.Equal(1, source.Calls);

        source.Fail = true;
        now = now.AddMinutes(16); // cache expired → a learn is attempted and fails
        Assert.NotNull(await provider.GetBaselineAsync("internet")); // stale snapshot still served
        Assert.Equal(2, source.Calls);
        // Within the backoff interval the failing source is NOT retried.
        Assert.NotNull(await provider.GetBaselineAsync("internet"));
        Assert.NotNull(await provider.GetBaselineAsync("internet"));
        Assert.Equal(2, source.Calls);
        // After the interval a retry happens (and fails again here).
        now = now.AddMinutes(16);
        Assert.NotNull(await provider.GetBaselineAsync("internet"));
        Assert.Equal(3, source.Calls);
    }
}

public sealed class SmartBrainAnomalyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
    // Latency baseline mean 20, σ 5 → warning threshold max(20+2·5, 20·1.5)=30, critical max(20+3.5·5,30)=37.5.
    private static TargetBaseline LatencyBaseline => SmartBrainFixtures.Baseline((BaselineMetric.LatencyMs, 20, 5));

    [Fact]
    public void SustainedLatencyElevation_OpensAfterPersistenceRounds_AsCritical()
    {
        var detector = new AnomalyDetector();
        Assert.Empty(detector.Evaluate(SmartBrainFixtures.Sample(T0, latency: 100), LatencyBaseline));
        Assert.Empty(detector.Evaluate(SmartBrainFixtures.Sample(T0.AddMinutes(1), latency: 110), LatencyBaseline));
        var opened = detector.Evaluate(SmartBrainFixtures.Sample(T0.AddMinutes(2), latency: 105), LatencyBaseline);
        var record = Assert.Single(opened);
        Assert.Equal(AnomalyKind.SustainedLatencyElevation, record.Kind);
        Assert.Equal(AnomalySeverity.Critical, record.Severity);
        Assert.Equal(T0, record.StartedAt); // started at the FIRST breaching round
        Assert.True(record.IsActive);
        Assert.Equal(20, record.BaselineMean, precision: 10);
        Assert.Single(detector.ActiveAnomalies);
    }

    [Fact]
    public void SingleLatencySpike_NeverOpens()
    {
        var detector = new AnomalyDetector();
        Assert.Empty(detector.Evaluate(SmartBrainFixtures.Sample(T0, latency: 500), LatencyBaseline));
        Assert.Empty(detector.Evaluate(SmartBrainFixtures.Sample(T0.AddMinutes(1), latency: 21), LatencyBaseline));
        Assert.Empty(detector.Evaluate(SmartBrainFixtures.Sample(T0.AddMinutes(2), latency: 19), LatencyBaseline));
        Assert.Empty(detector.ActiveAnomalies);
    }

    [Fact]
    public void Recovery_ClosesTheAnomaly_WithEndTime()
    {
        var detector = new AnomalyDetector();
        for (var i = 0; i < 3; i++)
            detector.Evaluate(SmartBrainFixtures.Sample(T0.AddMinutes(i), latency: 100), LatencyBaseline);
        Assert.Single(detector.ActiveAnomalies);
        var closed = detector.Evaluate(SmartBrainFixtures.Sample(T0.AddMinutes(3), latency: 22), LatencyBaseline);
        var record = Assert.Single(closed);
        Assert.False(record.IsActive);
        Assert.Equal(T0.AddMinutes(3), record.EndedAt);
        Assert.Equal(TimeSpan.FromMinutes(3), record.Duration);
        Assert.Empty(detector.ActiveAnomalies);
    }

    [Fact]
    public void LossBurst_SingleCriticalRound_OpensImmediately()
    {
        // Loss baseline mean 0, σ 1 → warning max(0+2, 0+5)=5, critical max(3.5, 5+5)=10.
        var baseline = SmartBrainFixtures.Baseline((BaselineMetric.PacketLossPercent, 0, 1));
        var detector = new AnomalyDetector();
        var opened = detector.Evaluate(SmartBrainFixtures.Sample(T0, loss: 50), baseline);
        var record = Assert.Single(opened);
        Assert.Equal(AnomalyKind.LossBurst, record.Kind);
        Assert.Equal(AnomalySeverity.Critical, record.Severity);
    }

    [Fact]
    public void LossBurst_WarningLevel_NeedsTwoRounds()
    {
        var baseline = SmartBrainFixtures.Baseline((BaselineMetric.PacketLossPercent, 0, 1));
        var detector = new AnomalyDetector();
        Assert.Empty(detector.Evaluate(SmartBrainFixtures.Sample(T0, loss: 7), baseline));
        var opened = detector.Evaluate(SmartBrainFixtures.Sample(T0.AddMinutes(1), loss: 8), baseline);
        Assert.Equal(AnomalySeverity.Warning, Assert.Single(opened).Severity);
    }

    [Fact]
    public void DnsSlowdown_UsesFloorAndPersistence()
    {
        // DNS baseline mean 50, σ 10 → warning max(50+20, 50+200)=250 (floor dominates).
        var baseline = SmartBrainFixtures.Baseline((BaselineMetric.DnsMs, 50, 10));
        var detector = new AnomalyDetector();
        Assert.Empty(detector.Evaluate(SmartBrainFixtures.Sample(T0, dns: 120), baseline)); // above mean+2σ but below floor
        Assert.Empty(detector.Evaluate(SmartBrainFixtures.Sample(T0.AddMinutes(1), dns: 300), baseline));
        var opened = detector.Evaluate(SmartBrainFixtures.Sample(T0.AddMinutes(2), dns: 320), baseline);
        Assert.Equal(AnomalyKind.DnsSlowdown, Assert.Single(opened).Kind);
    }

    [Fact]
    public void ThroughputCollapse_OpensAfterTwoLowRounds()
    {
        // Download baseline mean 100, σ 10 → warning min(100−20, 100·0.6)=60.
        var baseline = SmartBrainFixtures.Baseline((BaselineMetric.ThroughputDownloadMbps, 100, 10));
        var detector = new AnomalyDetector();
        Assert.Empty(detector.Evaluate(SmartBrainFixtures.Sample(T0, download: 50), baseline));
        var opened = detector.Evaluate(SmartBrainFixtures.Sample(T0.AddMinutes(1), download: 55), baseline);
        var record = Assert.Single(opened);
        Assert.Equal(AnomalyKind.ThroughputCollapse, record.Kind);
        Assert.Equal(AnomalySeverity.Warning, record.Severity);
    }

    [Fact]
    public void NullBaseline_AndNullMetrics_AreSilent()
    {
        var detector = new AnomalyDetector();
        Assert.Empty(detector.Evaluate(SmartBrainFixtures.Sample(T0, latency: 9999), null));
        Assert.Empty(detector.Evaluate(SmartBrainFixtures.Sample(T0), LatencyBaseline));
    }

    [Fact]
    public void ToNetworkEvent_CarriesStructuredEvidence_AndMapsSeverity()
    {
        var record = new AnomalyRecord("internet", AnomalyKind.LossBurst, AnomalySeverity.Critical,
            50, 0, 10, T0, null);
        var e = AnomalyEventFactory.ToNetworkEvent(record, sessionId: 42);
        Assert.Equal(EventCategory.PacketLoss, e.Category);
        Assert.Equal(EventSeverity.Critical, e.Severity);
        Assert.Equal(42, e.SessionId);
        Assert.Contains("anomaly=LossBurst", e.Evidence, StringComparison.Ordinal);
        Assert.Contains("observed=50.0", e.Evidence, StringComparison.Ordinal);
        var recovery = AnomalyEventFactory.ToNetworkEvent(record with { EndedAt = T0.AddMinutes(5) });
        Assert.Equal(EventSeverity.Informational, recovery.Severity);
    }
}

public sealed class SmartBrainRootCauseTests
{
    private static RootCauseSignals Signals(
        bool? gatewayUp = true, bool? internetUp = true, double? gatewayMs = 5, double? internetMs = 40,
        bool? dnsOk = true, double? dnsMs = 30, bool? httpOk = true, bool massOutage = false,
        double? gatewayBaseline = 5, double? internetBaseline = 40, double? loss = 0) =>
        new(gatewayUp, internetUp, gatewayMs, internetMs, dnsOk, dnsMs, httpOk, massOutage,
            gatewayBaseline, internetBaseline, loss);

    [Fact]
    public void GatewayDown_IsLocalGatewayProblem() =>
        Assert.Equal(HintKind.LocalGatewayProblem,
            RootCauseAnalyzer.Analyze(Signals(gatewayUp: false, internetUp: false)).Kind);

    [Fact]
    public void GatewayUpInternetDown_IsIspOutage_MassOutageRaisesConfidence()
    {
        var hint = RootCauseAnalyzer.Analyze(Signals(internetUp: false));
        Assert.Equal(HintKind.IspOutage, hint.Kind);
        var mass = RootCauseAnalyzer.Analyze(Signals(internetUp: false, massOutage: true));
        Assert.Equal(HintKind.IspOutage, mass.Kind);
        Assert.True(mass.ConfidencePercent > hint.ConfidencePercent);
    }

    [Fact]
    public void InternetUpDnsFailing_IsDnsProblem() =>
        Assert.Equal(HintKind.DnsProblem, RootCauseAnalyzer.Analyze(Signals(dnsOk: false)).Kind);

    [Fact]
    public void GatewayFarAboveBaseline_WithInternetDegraded_IsWifiOrLanSuspect() =>
        Assert.Equal(HintKind.WifiOrLanSuspect, RootCauseAnalyzer.Analyze(
            Signals(gatewayMs: 90, gatewayBaseline: 10, internetMs: 200, internetBaseline: 50)).Kind);

    [Fact]
    public void GatewayFarAboveBaseline_WithHealthyInternet_IsLocalGatewayProblem() =>
        Assert.Equal(HintKind.LocalGatewayProblem, RootCauseAnalyzer.Analyze(
            Signals(gatewayMs: 90, gatewayBaseline: 10, internetMs: 55, internetBaseline: 50)).Kind);

    [Fact]
    public void OnlyTargetLatencyElevated_IsTargetSpecific() =>
        Assert.Equal(HintKind.TargetSpecific, RootCauseAnalyzer.Analyze(
            Signals(internetMs: 300, internetBaseline: 100)).Kind);

    [Fact]
    public void HealthySignals_AreUnknown_NotAGuess()
    {
        var hint = RootCauseAnalyzer.Analyze(Signals());
        Assert.Equal(HintKind.Unknown, hint.Kind);
        Assert.Equal(0, hint.ConfidencePercent);
    }

    [Fact]
    public void NoSignals_AreUnknown()
    {
        var hint = RootCauseAnalyzer.Analyze(new RootCauseSignals(null, null, null, null, null, null, null, false));
        Assert.Equal(HintKind.Unknown, hint.Kind);
    }
}

public sealed class SmartBrainHistoryQuestionTests
{
    // Thursday 2026-11-26, 14:00 at +03:30 (fixed clock; week starts Monday 2026-11-23).
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 14, 0, 0, TimeSpan.FromHours(3.5));

    private sealed class FakeSource : IHistoryQuerySource
    {
        public int Calls;
        public DateTimeOffset LastFrom;
        public DateTimeOffset LastTo;

        public Task<IReadOnlyList<OutageInterval>> GetOutagesAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
        {
            Calls++;
            LastFrom = fromUtc;
            LastTo = toUtc;
            IReadOnlyList<OutageInterval> outages =
            [
                new OutageInterval(fromUtc.AddHours(2), fromUtc.AddHours(2).AddMinutes(15)),
                new OutageInterval(fromUtc.AddHours(5), fromUtc.AddHours(5).AddMinutes(45))
            ];
            return Task.FromResult(outages);
        }

        public Task<LatencyExtreme?> GetWorstLatencyAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
        {
            Calls++;
            LastFrom = fromUtc;
            LastTo = toUtc;
            return Task.FromResult<LatencyExtreme?>(new LatencyExtreme(432, fromUtc.AddHours(3), "monitor:internet"));
        }
    }

    private static (HistoryQuestionService Service, FakeSource Source) Create()
    {
        var source = new FakeSource();
        return (new HistoryQuestionService(source, clock: () => Now), source);
    }

    [Fact]
    public async Task English_WhenYesterday_ListsOutagesInYesterdayWindow()
    {
        var (service, source) = Create();
        var answer = await service.AskAsync("When did the internet drop yesterday?");
        Assert.True(answer.Understood);
        Assert.Equal(HistoryIntent.WhenDidOutagesHappen, answer.Intent);
        Assert.Equal(HistoryWindowKind.Yesterday, answer.Window);
        Assert.Equal(new DateTimeOffset(2026, 11, 25, 0, 0, 0, Now.Offset), answer.From);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 0, 0, 0, Now.Offset), answer.To);
        Assert.Equal(2, answer.Outages.Count);
        Assert.Equal(answer.From, source.LastFrom);
    }

    [Fact]
    public async Task English_HowManyThisWeek_CountsFromMonday()
    {
        var (service, _) = Create();
        var answer = await service.AskAsync("How many outages were there this week?");
        Assert.Equal(HistoryIntent.OutageCount, answer.Intent);
        Assert.Equal(HistoryWindowKind.ThisWeek, answer.Window);
        Assert.Equal(new DateTimeOffset(2026, 11, 23, 0, 0, 0, Now.Offset), answer.From);
        Assert.Equal(2, answer.OutageCount);
    }

    [Fact]
    public async Task English_LongestOutageToday_ReturnsMaxDuration()
    {
        var (service, _) = Create();
        var answer = await service.AskAsync("How long was the longest outage today?");
        Assert.Equal(HistoryIntent.LongestOutage, answer.Intent);
        Assert.Equal(HistoryWindowKind.Today, answer.Window);
        Assert.Equal(TimeSpan.FromMinutes(45), answer.LongestOutage);
    }

    [Fact]
    public async Task English_WorstLatencyYesterday_ReturnsExtreme()
    {
        var (service, _) = Create();
        var answer = await service.AskAsync("What was the worst latency yesterday?");
        Assert.Equal(HistoryIntent.WorstLatency, answer.Intent);
        Assert.NotNull(answer.WorstLatency);
        Assert.Equal(432, answer.WorstLatency!.ValueMs, precision: 10);
    }

    [Fact]
    public async Task Persian_WhenYesterday()
    {
        var (service, _) = Create();
        var answer = await service.AskAsync("دیروز اینترنت کی قطع شد؟");
        Assert.Equal(HistoryIntent.WhenDidOutagesHappen, answer.Intent);
        Assert.Equal(HistoryWindowKind.Yesterday, answer.Window);
        Assert.Equal(2, answer.Outages.Count);
    }

    [Fact]
    public async Task Persian_HowManyThisWeek()
    {
        var (service, _) = Create();
        var answer = await service.AskAsync("این هفته چند بار قطع شد؟");
        Assert.Equal(HistoryIntent.OutageCount, answer.Intent);
        Assert.Equal(HistoryWindowKind.ThisWeek, answer.Window);
        Assert.Equal(2, answer.OutageCount);
    }

    [Fact]
    public async Task Persian_LongestOutageToday_WithZwnjSpelling()
    {
        var (service, _) = Create();
        var answer = await service.AskAsync("طولانی‌ترین قطعی امروز چقدر بود؟");
        Assert.Equal(HistoryIntent.LongestOutage, answer.Intent);
        Assert.Equal(TimeSpan.FromMinutes(45), answer.LongestOutage);
    }

    [Fact]
    public async Task Persian_WorstPingYesterday()
    {
        var (service, _) = Create();
        var answer = await service.AskAsync("بدترین پینگ دیروز چقدر بود؟");
        Assert.Equal(HistoryIntent.WorstLatency, answer.Intent);
        Assert.NotNull(answer.WorstLatency);
    }

    [Fact]
    public async Task Persian_ArabicLetterVariants_AreUnderstood()
    {
        var (service, _) = Create();
        // Same question as Persian_WhenYesterday but typed with Arabic ي/ك.
        var answer = await service.AskAsync("ديروز اينترنت كي قطع شد؟");
        Assert.Equal(HistoryIntent.WhenDidOutagesHappen, answer.Intent);
        Assert.Equal(HistoryWindowKind.Yesterday, answer.Window);
    }

    [Fact]
    public void Normalize_FoldsPersianAndArabicDigits()
    {
        Assert.Equal("123", HistoryQuestionService.Normalize("۱۲۳"));
        Assert.Equal("123", HistoryQuestionService.Normalize("١٢٣"));
        Assert.Equal("24", HistoryQuestionService.Normalize("۲۴"));
    }

    [Fact]
    public async Task UnrecognizedQuestion_ReturnsNotUnderstood_WithoutQuerying()
    {
        var (service, source) = Create();
        var answer = await service.AskAsync("What is the weather like tomorrow?");
        Assert.False(answer.Understood);
        Assert.Equal(HistoryIntent.NotUnderstood, answer.Intent);
        Assert.Equal(0, source.Calls);
        var persian = await service.AskAsync("هوا فردا چطور است؟");
        Assert.Equal(HistoryIntent.NotUnderstood, persian.Intent);
    }

    [Fact]
    public async Task NoWindowWord_DefaultsToToday()
    {
        var (service, _) = Create();
        var answer = await service.AskAsync("When did the internet drop?");
        Assert.Equal(HistoryWindowKind.Today, answer.Window);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 0, 0, 0, Now.Offset), answer.From);
    }
}

public sealed class SmartBrainRepositoryTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ndsp-smartbrain-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
    private Database _db = null!;
    private SessionRepository _sessions = null!;
    private MeasurementWriter _writer = null!;
    private long _sessionId;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _db = new Database(Path.Combine(_dir, "test.db"), NullLogger<Database>.Instance);
        await _db.InitializeAsync();
        _sessions = new SessionRepository(_db);
        _writer = new MeasurementWriter(_db);
        _sessionId = await _sessions.CreateSessionAsync("seed", "Monitoring", null);
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private static MonitorSampleModel Sample(DateTimeOffset ts, double? internetMs, bool internetUp = true,
        double? gatewayMs = 5, double? dnsMs = 40) =>
        new(ts, gatewayMs, internetMs, 0, 1, dnsMs, 100, true, internetUp, true, true);

    private static PingResult Ping(string target, double avgMs, DateTimeOffset at) => new(
        target, [], new PingStatistics(target, 10, 10, 0, avgMs - 2, avgMs + 2, avgMs, avgMs, 2, 1, EndpointFamily.IPv4), at);

    [Fact]
    public async Task BaselineRepository_AggregatesPingHistory_AndFiltersByWindow()
    {
        var pings = new List<PingResult>();
        for (var i = 0; i < 40; i++)
            pings.Add(Ping("1.1.1.1", i % 2 == 0 ? 10 : 30, SmartBrainFixtures.WindowStart.AddDays(1).AddMinutes(i)));
        // Outside the window: must not pollute the learned baseline.
        for (var i = 0; i < 5; i++)
            pings.Add(Ping("1.1.1.1", 999, SmartBrainFixtures.WindowStart.AddDays(-10).AddMinutes(i)));
        foreach (var ping in pings) await _writer.SavePingAsync(_sessionId, ping);

        var repo = new BaselineRepository(_db);
        var baselines = await repo.GetBaselinesAsync(SmartBrainFixtures.WindowStart, SmartBrainFixtures.WindowEnd, minSamples: 30);
        var target = Assert.Single(baselines, b => b.Target == "1.1.1.1");
        var latency = target.Get(BaselineMetric.LatencyMs);
        Assert.NotNull(latency);
        Assert.Equal(40, latency!.SampleCount);
        Assert.Equal(20, latency.Mean, precision: 10);
        Assert.Equal(10, latency.StdDev, precision: 10);
        Assert.True(latency.IsSufficient);
    }

    [Fact]
    public async Task BaselineRepository_MonitorSamples_ExposeInternetAndGateway_AndInsufficientCounts()
    {
        var samples = new List<MonitorSampleModel>();
        for (var i = 0; i < 10; i++)
            samples.Add(Sample(SmartBrainFixtures.WindowStart.AddDays(2).AddMinutes(i), internetMs: 50));
        await _writer.SaveSamplesAsync(_sessionId, samples);

        var repo = new BaselineRepository(_db);
        var strict = await repo.GetBaselinesAsync(SmartBrainFixtures.WindowStart, SmartBrainFixtures.WindowEnd, minSamples: 30);
        var internet = Assert.Single(strict, b => b.Target == "internet");
        Assert.Equal(10, internet.Get(BaselineMetric.LatencyMs)!.SampleCount);
        Assert.False(internet.Get(BaselineMetric.LatencyMs)!.IsSufficient);
        Assert.False(internet.HasSufficientData);
        var relaxed = await repo.GetBaselinesAsync(SmartBrainFixtures.WindowStart, SmartBrainFixtures.WindowEnd, minSamples: 5);
        Assert.True(Assert.Single(relaxed, b => b.Target == "internet").HasSufficientData);
        Assert.NotNull(Assert.Single(relaxed, b => b.Target == "gateway").Get(BaselineMetric.LatencyMs));
    }

    [Fact]
    public async Task BaselineRepository_SpeedTests_ProduceThroughputBaseline()
    {
        var trends = new HistoryTrendRepository(_db);
        var at = SmartBrainFixtures.WindowStart.AddDays(3);
        for (var i = 0; i < 3; i++)
            await trends.RecordSpeedTestAsync(at.AddHours(i), 100, 20, 15, "https://speed.example", null);
        var repo = new BaselineRepository(_db);
        var baselines = await repo.GetBaselinesAsync(SmartBrainFixtures.WindowStart, SmartBrainFixtures.WindowEnd, minSamples: 3);
        var target = Assert.Single(baselines, b => b.Target == "https://speed.example");
        Assert.Equal(100, target.Get(BaselineMetric.ThroughputDownloadMbps)!.Mean, precision: 10);
        Assert.Equal(20, target.Get(BaselineMetric.ThroughputUploadMbps)!.Mean, precision: 10);
    }

    [Fact]
    public async Task HistoryQueryRepository_DerivesOutageIntervals_FromTransitions()
    {
        var day = new DateTimeOffset(2026, 11, 25, 0, 0, 0, TimeSpan.Zero);
        var samples = new[]
        {
            Sample(day.AddHours(10), 30),
            Sample(day.AddHours(10).AddMinutes(5), null, internetUp: false),
            Sample(day.AddHours(10).AddMinutes(10), null, internetUp: false),
            Sample(day.AddHours(10).AddMinutes(20), 250),
            Sample(day.AddHours(11), null, internetUp: false)
        };
        await _writer.SaveSamplesAsync(_sessionId, samples);
        var repo = new HistoryQueryRepository(_db);
        var outages = await repo.GetOutagesAsync(day, day.AddHours(12));
        Assert.Equal(2, outages.Count);
        Assert.Equal(day.AddHours(10).AddMinutes(5), outages[0].StartedAt);
        Assert.Equal(day.AddHours(10).AddMinutes(20), outages[0].EndedAt);
        Assert.Equal(TimeSpan.FromMinutes(15), outages[0].Duration);
        Assert.Equal(day.AddHours(11), outages[1].StartedAt);
        Assert.Null(outages[1].EndedAt); // still down at the window end
    }

    [Fact]
    public async Task HistoryQuestionService_OverRealRepository_AnswersFromStoredSamples()
    {
        var day = new DateTimeOffset(2026, 11, 25, 0, 0, 0, TimeSpan.Zero);
        var samples = new[]
        {
            Sample(day.AddHours(9), 25),
            Sample(day.AddHours(9).AddMinutes(30), null, internetUp: false),
            Sample(day.AddHours(10), 300)
        };
        await _writer.SaveSamplesAsync(_sessionId, samples);
        var service = new HistoryQuestionService(new HistoryQueryRepository(_db),
            clock: () => day.AddHours(15));
        var when = await service.AskAsync("When did the internet drop today?");
        Assert.Equal(HistoryIntent.WhenDidOutagesHappen, when.Intent);
        var outage = Assert.Single(when.Outages);
        Assert.Equal(day.AddHours(9).AddMinutes(30), outage.StartedAt);
        Assert.Equal(day.AddHours(10), outage.EndedAt);
        var worst = await service.AskAsync("What was the worst latency today?");
        Assert.NotNull(worst.WorstLatency);
        Assert.Equal(300, worst.WorstLatency!.ValueMs, precision: 10);
    }
}

public sealed class SmartBrainMonitoringIntegrationTests
{
    private sealed class FakePing : IPingService
    {
        public double AverageMs = 100;
        public Task<PingResult> PingAsync(string target, int count, int timeoutMs, int intervalMs, CancellationToken ct = default) =>
            PingOnceAsync(target, timeoutMs, ct);
        public async Task<PingResult> PingOnceAsync(string target, int timeoutMs, CancellationToken ct = default)
        {
            await Task.Delay(5, ct);
            return new PingResult(target, [],
                new PingStatistics(target, 1, 1, 0, AverageMs, AverageMs, AverageMs, AverageMs, null, null, EndpointFamily.Unknown),
                DateTimeOffset.UtcNow);
        }
        public Task<bool> IsReachableAsync(string target, int timeoutMs, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class FakeDns : IDnsService
    {
        public Task<DnsAnswer> QueryAsync(string name, string recordType, string? resolver, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new DnsAnswer(name, recordType, resolver ?? "System", true, 10, ["1.2.3.4"], null, DateTimeOffset.UtcNow));
        public Task<IReadOnlyList<DnsAnswer>> BenchmarkAsync(string name, IReadOnlyList<string> resolvers, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DnsAnswer>>([]);
        public Task<string?> ReverseLookupAsync(System.Net.IPAddress address, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class FakeHttp : IHttpProbeService
    {
        public Task<HttpProbeResultModel> ProbeAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new HttpProbeResultModel(target, true, 0, 0, 0, 1, 2, 200, "OK", 10, null,
                null, null, null, new Dictionary<string, string>(), null, DateTimeOffset.UtcNow));
        public Task<TlsCertificateInfo> CheckCertificateAsync(string host, int port, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new TlsCertificateInfo(host, true, null, null, null, null, null, null, [], null));
    }

    private sealed class ListRecorder : IEventRecorder
    {
        private readonly object _sync = new();
        private readonly List<NetworkEvent> _events = [];
        public event EventHandler<NetworkEvent>? EventRecorded { add { } remove { } }
        public Task RecordAsync(NetworkEvent e)
        {
            lock (_sync) { _events.Add(e); }
            return Task.CompletedTask;
        }
        public NetworkEvent[] Snapshot() { lock (_sync) { return _events.ToArray(); } }
    }

    private sealed class NoopPersistence : IMeasurementPersistence
    {
        public Task SaveMonitorSampleAsync(long sessionId, MonitorSampleModel sample) => Task.CompletedTask;
    }

    private sealed class StaticBaselineProvider : IBaselineProvider
    {
        private readonly IReadOnlyDictionary<string, TargetBaseline> _byTarget;
        public StaticBaselineProvider(IReadOnlyDictionary<string, TargetBaseline> byTarget) => _byTarget = byTarget;
        public Task<TargetBaseline?> GetBaselineAsync(string target, CancellationToken ct = default) =>
            Task.FromResult(_byTarget.TryGetValue(target, out var baseline) ? baseline : null);
    }

    private static async Task WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(100);
        }
        Assert.True(condition(), "Condition was not met within the timeout.");
    }

    [Fact]
    public async Task MonitoringEngine_WithDetector_RecordsAnomalyAsNetworkEvent()
    {
        var recorder = new ListRecorder();
        var baselines = new Dictionary<string, TargetBaseline>(StringComparer.OrdinalIgnoreCase)
        {
            ["internet"] = SmartBrainFixtures.Baseline(
                (BaselineMetric.LatencyMs, 20, 5), (BaselineMetric.DnsMs, 50, 10),
                (BaselineMetric.PacketLossPercent, 0, 1), (BaselineMetric.JitterMs, 2, 1)),
            ["gateway"] = SmartBrainFixtures.Baseline((BaselineMetric.LatencyMs, 5, 1)) with { Target = "gateway" }
        };
        var engine = new MonitoringEngine(new FakePing(), new FakeDns(), new FakeHttp(), recorder,
            new NoopPersistence(), anomalyDetector: new AnomalyDetector(),
            baselineProvider: new StaticBaselineProvider(baselines));
        var raised = new List<AnomalyRecord>();
        engine.AnomalyRaised += (_, record) => { lock (raised) { raised.Add(record); } };
        await engine.StartAsync("192.168.1.1", intervalSeconds: 1, latencyWarningMs: 10_000,
            lossWarningPercent: 100, jitterWarningMs: 10_000, sessionId: 7);
        try
        {
            await WaitForAsync(
                () => recorder.Snapshot().Any(e => e.Evidence.Contains("anomaly=SustainedLatencyElevation", StringComparison.Ordinal)),
                TimeSpan.FromSeconds(20));
        }
        finally
        {
            await engine.StopAsync();
        }
        var anomalyEvent = recorder.Snapshot().First(e => e.Evidence.Contains("anomaly=", StringComparison.Ordinal));
        Assert.Equal(7, anomalyEvent.SessionId);
        Assert.Equal(EventCategory.Latency, anomalyEvent.Category);
        lock (raised) { Assert.NotEmpty(raised); }
    }

    [Fact]
    public async Task MultiTargetMonitor_WithDetector_RecordsAnomalyAsNetworkEvent()
    {
        var recorder = new ListRecorder();
        var baselines = new Dictionary<string, TargetBaseline>(StringComparer.OrdinalIgnoreCase)
        {
            ["1.1.1.1"] = SmartBrainFixtures.Baseline(
                (BaselineMetric.LatencyMs, 20, 5), (BaselineMetric.PacketLossPercent, 0, 1)) with { Target = "1.1.1.1" }
        };
        var monitor = new MultiTargetMonitor(new FakePing(), new FakeHttp(), recorder,
            anomalyDetector: new AnomalyDetector(), baselineProvider: new StaticBaselineProvider(baselines));
        var raised = new List<AnomalyRecord>();
        monitor.AnomalyRaised += (_, record) => { lock (raised) { raised.Add(record); } };
        var targets = new[] { new MonitorTarget { Name = "ext", Host = "1.1.1.1", Kind = MonitorTargetKind.Ping } };
        await monitor.StartAsync(targets, intervalSeconds: 1, latencyWarningMs: 10_000);
        try
        {
            await WaitForAsync(
                () => recorder.Snapshot().Any(e => e.Evidence.Contains("anomaly=SustainedLatencyElevation", StringComparison.Ordinal)),
                TimeSpan.FromSeconds(20));
        }
        finally
        {
            await monitor.StopAsync();
        }
        lock (raised) { Assert.NotEmpty(raised); }
    }
}
