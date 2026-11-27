using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Repositories;
using NetworkDiagnostic.Monitoring;
using Xunit;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntegrationTests;

/// <summary>
/// v2.8.0 item 6 ACCEPTANCE follow-through — the owner's criterion is not
/// merely that multi-target events persist (Phase 1 proved that) but that
/// multi-target LATENCY data actually renders on the charts.
///
/// Pre-2.8 trace (the gap this closes): per-probe latency existed ONLY in
/// the MultiTargetMonitor's in-memory TargetStatusTracker snapshots. The
/// desktop Multi-Target section had no chart at all (a status grid fed
/// from those snapshots), and the web dashboard snapshot carried no
/// multi-target data whatsoever. Nothing per-target was persisted except
/// alert events, so no chart surface could plot latency history.
///
/// The fix: migration v5 (multi_target_samples, deliberately sessionless —
/// no sessions FK, so it can never repeat the item 26 FK fault) +
/// MultiTargetSampleRepository, written by the monitor for EVERY probe
/// and read back through IMultiTargetSampleStore.QueryAsync — the exact
/// query the desktop overlay chart / grid sparklines and the web
/// multi-target section use.
///
/// These tests run the REAL monitor (targets supplied exactly the way the
/// GUI supplies them — AppSettings.MonitorTargets via StartAsync(settings))
/// against the REAL repository on a REAL SQLite file.
/// </summary>
public sealed class MultiTargetSamplesPersistenceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-mtsamples-" + Guid.NewGuid().ToString("N"));
    private readonly Database _db;
    private readonly MultiTargetSampleRepository _samples;

    public MultiTargetSamplesPersistenceTests()
    {
        Directory.CreateDirectory(_root);
        _db = new Database(Path.Combine(_root, "data.db"), NullLogger<Database>.Instance);
        _db.InitializeAsync().GetAwaiter().GetResult();
        _samples = new MultiTargetSampleRepository(_db);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed class FakePing : IPingService
    {
        public HashSet<string> DownHosts { get; } = [];

        public Task<PingResult> PingAsync(string target, int count, int timeoutMs, int intervalMs, CancellationToken ct = default)
            => PingOnceAsync(target, timeoutMs, ct);

        public Task<PingResult> PingOnceAsync(string target, int timeoutMs, CancellationToken ct = default)
        {
            var received = DownHosts.Contains(target) ? 0 : 1;
            var stats = new PingStatistics(target, 1, received, received == 0 ? 100 : 0,
                received == 0 ? null : 25.0, received == 0 ? null : 25.0,
                received == 0 ? null : 25.0, received == 0 ? null : 25.0,
                null, null, EndpointFamily.Unknown);
            return Task.FromResult(new PingResult(target, [], stats, DateTimeOffset.UtcNow));
        }


        public Task<bool> IsReachableAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(!DownHosts.Contains(target));
    }

    private sealed class FakeHttp : IHttpProbeService
    {
        public Task<HttpProbeResultModel> ProbeAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new HttpProbeResultModel(target, true, 0, 0, 0, 1, 42, 200,
                "OK", 10, null, null, null, null,
                new Dictionary<string, string>(), null, DateTimeOffset.UtcNow));

        public Task<TlsCertificateInfo> CheckCertificateAsync(string host, int port, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new TlsCertificateInfo(host, true, null, null, null, null, null, null, [], null));
    }

    [Fact]
    public async Task MultiTargetSamples_UiCreatedTarget_PersistAndReadBackThroughTheChartQuery()
    {
        var ping = new FakePing();
        ping.DownHosts.Add("downhost.example");
        var faults = new List<Exception>();
        var monitor = new MultiTargetMonitor(ping, new FakeHttp(), events: null,
            anomalyDetector: null, baselineProvider: null, samples: _samples);
        monitor.Faulted += (_, ex) => { lock (faults) faults.Add(ex); };

        // The GUI path: targets come from AppSettings.MonitorTargets and the
        // monitor is started from the settings object.
        var settings = new AppSettings
        {
            MultiTargetEnabled = true,
            MultiTargetIntervalSeconds = 1,
            LatencyWarningMs = 150,
            MonitorTargets =
            [
                new MonitorTarget { Name = "uphost", Host = "uphost.example", Group = "g", Kind = MonitorTargetKind.Ping },
                new MonitorTarget { Name = "downhost", Host = "downhost.example", Group = "g", Kind = MonitorTargetKind.Ping }
            ]
        };
        await monitor.StartAsync(settings);
        IReadOnlyList<MultiTargetSampleSeries> series = [];
        try
        {
            // Poll the exact read-back the charts use until both targets
            // have a plottable series (no fixed sleep).
            var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
            while (DateTimeOffset.UtcNow < deadline)
            {
                series = await _samples.QueryAsync(null);
                var up = series.FirstOrDefault(s => s.Host == "uphost.example");
                var down = series.FirstOrDefault(s => s.Host == "downhost.example");
                if (up is { Points.Count: >= 2 } && down is { Points.Count: >= 2 }) break;
                await Task.Delay(200);
            }
        }
        finally
        {
            await monitor.StopAsync();
        }

        // The chart series: non-empty, oldest first, with real latency
        // values for the reachable target — this is what the desktop
        // overlay chart and the web grid plot.
        var upSeries = Assert.Single(series, s => s.Host == "uphost.example");
        Assert.True(upSeries.Points.Count >= 2, $"Expected >= 2 persisted samples, got {upSeries.Points.Count}.");
        Assert.All(upSeries.Points, p =>
        {
            Assert.True(p.Reachable);
            Assert.Equal(25.0, p.LatencyMs);
        });
        Assert.Equal(upSeries.Points.OrderBy(p => p.Timestamp), upSeries.Points);

        // Down-target probes persist too, as unreachable samples with no
        // latency (the charts render these as gaps / event markers).
        var downSeries = Assert.Single(series, s => s.Host == "downhost.example");
        Assert.True(downSeries.Points.Count >= 2);
        Assert.All(downSeries.Points, p =>
        {
            Assert.False(p.Reachable);
            Assert.Null(p.LatencyMs);
        });

        lock (faults) Assert.Empty(faults);
    }

    [Fact]
    public async Task MultiTargetSamples_RetentionPurge_RemovesOnlySamplesOlderThanTheCutoff()
    {
        // v2.9.0 (Part C, finding 2): DeleteOlderThanAsync previously had
        // NO caller — the table grew without bound. RetentionService, the
        // startup purge and the Settings manual purge now all call it;
        // this pins the repository half of that wiring.
        var now = DateTimeOffset.UtcNow;
        await _samples.RecordAsync("a", "a.example", now.AddDays(-40), 10, reachable: true);
        await _samples.RecordAsync("a", "a.example", now.AddDays(-39), 11, reachable: true);
        await _samples.RecordAsync("a", "a.example", now.AddDays(-1), 12, reachable: true);

        var removed = await _samples.DeleteOlderThanAsync(now.AddDays(-30));
        Assert.Equal(2, removed);

        var series = await _samples.QueryAsync(null);
        var a = Assert.Single(series, s => s.Host == "a.example");
        Assert.Single(a.Points);
        Assert.Equal(12.0, a.Points[0].LatencyMs);
    }

    [Fact]
    public async Task MultiTargetSamples_Query_CapsPerTargetAndHonoursFromFilter()
    {
        var t0 = DateTimeOffset.UtcNow.AddHours(-2);
        for (var i = 0; i < 10; i++)
            await _samples.RecordAsync("a", "a.example", t0.AddMinutes(i * 10), 10 + i, reachable: true);
        await _samples.RecordAsync("b", "b.example", t0.AddMinutes(5), null, reachable: false);

        var capped = await _samples.QueryAsync(null, maxPointsPerTarget: 3);
        var a = Assert.Single(capped, s => s.Host == "a.example");
        Assert.Equal(3, a.Points.Count);
        // The cap keeps the MOST RECENT points, still oldest first.
        Assert.Equal(17.0, a.Points[0].LatencyMs);
        Assert.Equal(19.0, a.Points[^1].LatencyMs);

        var filtered = await _samples.QueryAsync(t0.AddMinutes(55));
        var fa = Assert.Single(filtered, s => s.Host == "a.example");
        Assert.All(fa.Points, p => Assert.True(p.Timestamp >= t0.AddMinutes(55)));
        Assert.DoesNotContain(filtered, s => s.Host == "b.example");
    }
}
