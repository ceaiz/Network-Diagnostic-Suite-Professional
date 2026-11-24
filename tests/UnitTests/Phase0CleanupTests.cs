using System.Globalization;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.4.0 Phase 0 regression tests: one test per defect fixed in the cleanup
/// pass that is testable without a network or a Windows desktop.
/// </summary>
public sealed class Phase0CleanupTests
{
    // ── MultiTargetMonitor stop timeout (was swallowed; MonitoringEngine
    //    already surfaced it since v2.3.0) ──────────────────────────────────

    private sealed class HangingPing : IPingService
    {
        public Task<PingResult> PingAsync(string target, int count, int timeoutMs, int intervalMs, CancellationToken ct = default) =>
            PingOnceAsync(target, timeoutMs, ct);

        public async Task<PingResult> PingOnceAsync(string target, int timeoutMs, CancellationToken ct = default)
        {
            // Deliberately ignores the cancellation token: the probe outlives
            // the monitor's 10 s stop budget, which is exactly the drain
            // failure StopAsync must surface through Faulted.
            await Task.Delay(TimeSpan.FromSeconds(11), CancellationToken.None);
            var stats = new PingStatistics(target, 1, 1, 0, 10, 10, 10, 10, null, null, EndpointFamily.Unknown);
            return new PingResult(target, [], stats, DateTimeOffset.UtcNow);
        }

        public async IAsyncEnumerable<PingResult> PingContinuousAsync(string target, int timeoutMs, int intervalMs,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            while (!ct.IsCancellationRequested) yield return await PingOnceAsync(target, timeoutMs, ct);
        }

        public Task<bool> IsReachableAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(true);
    }

    private sealed class FakeHttp : IHttpProbeService
    {
        public Task<HttpProbeResultModel> ProbeAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<TlsCertificateInfo> CheckCertificateAsync(string host, int port, int timeoutMs, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task MultiTargetMonitor_stop_timeout_is_surfaced_through_Faulted()
    {
        var monitor = new MultiTargetMonitor(new HangingPing(), new FakeHttp());
        Exception? fault = null;
        monitor.Faulted += (_, ex) => fault = ex;

        await monitor.StartAsync(
            [new MonitorTarget { Name = "hang", Host = "hang.example.com", Kind = MonitorTargetKind.Ping }],
            intervalSeconds: 60, latencyWarningMs: 150);
        // Let the loop reach the hanging probe before stopping.
        await Task.Delay(700);
        await monitor.StopAsync();

        Assert.IsType<TimeoutException>(fault);
    }

    // ── DashboardHttpServer disposal (CA1001) ──────────────────────────────

    [Fact]
    public void DashboardHttpServer_dispose_without_start_is_safe_and_idempotent()
    {
        var server = new DashboardHttpServer(new DashboardServerOptions { Port = 0, AccessToken = "t" });
        server.Dispose();
        server.Dispose(); // second dispose must be a no-op
        Assert.False(server.IsRunning);
    }

    [Fact]
    public async Task DashboardHttpServer_start_stop_dispose_cycle()
    {
        var server = new DashboardHttpServer(new DashboardServerOptions
        {
            Port = 18787,
            RequireToken = true,
            AccessToken = "secret",
            Html = "<html>ok</html>",
            SnapshotProvider = _ => Task.FromResult<object?>(new { ok = true })
        });
        server.Start();
        Assert.True(server.IsRunning);
        await server.StopAsync();
        Assert.False(server.IsRunning);
        server.Dispose();
        server.Dispose();
    }

    // ── Owned-HttpClient services are disposable (CA1001) ──────────────────

    [Fact]
    public void GeoIpService_dispose_is_idempotent()
    {
        // Smoke test with an explicit assertion: double disposal must not throw.
        var service = new GeoIpService();
        var ex = Record.Exception(() => { service.Dispose(); service.Dispose(); });
        Assert.Null(ex);
    }

    [Fact]
    public void NetworkInventoryService_dispose_is_idempotent()
    {
        // Smoke test with an explicit assertion: double disposal must not throw.
        var service = new NetworkInventoryService();
        var ex = Record.Exception(() => { service.Dispose(); service.Dispose(); });
        Assert.Null(ex);
    }

    // ── DnsCache expired-entry eviction (unbounded growth) ─────────────────

    private sealed class FakeDns : IDnsService
    {
        public Task<DnsAnswer> QueryAsync(string name, string recordType, string? resolver, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new DnsAnswer(name, recordType, resolver ?? "test", true, 5, ["1.2.3.4"], null, DateTimeOffset.UtcNow));

        public Task<IReadOnlyList<DnsAnswer>> BenchmarkAsync(string name, IReadOnlyList<string> resolvers, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DnsAnswer>>([]);

        public Task<string?> ReverseLookupAsync(System.Net.IPAddress address, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }

    [Fact]
    public async Task DnsCache_insert_evicts_expired_entries()
    {
        var dns = new FakeDns();
        var cache = new DnsCache(TimeSpan.FromMilliseconds(40));
        await cache.QueryAsync(dns, "one.example", "A", null, 1000);
        await cache.QueryAsync(dns, "two.example", "A", null, 1000);
        Assert.Equal(2, cache.EntryCount);

        await Task.Delay(90); // both entries expire
        await cache.QueryAsync(dns, "three.example", "A", null, 1000);

        // The insert of the fresh entry swept the two expired ones.
        Assert.Equal(1, cache.EntryCount);
        Assert.Equal(0, cache.ExpiredEntries);
    }

    // ── OutputPaths run-folder names are culture-independent (CA1305) ──────
    // Under fa-IR, a culture-sensitive format would render the Persian
    // calendar and Persian digits; the folder name must stay the invariant
    // Gregorian/Latin form other tooling (and ListRunFolders) expects.

    [Fact]
    public void OutputPaths_NewRunFolder_uses_invariant_format_under_persian_culture()
    {
        var root = Path.Combine(Path.GetTempPath(), "ndsp-phase0-" + Guid.NewGuid().ToString("N"));
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fa-IR");
            var stamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
            var path = OutputPaths.NewRunFolder(stamp, root);
            Assert.Equal("Test_2026-01-02_03-04-05", Path.GetFileName(path));
            Assert.True(Directory.Exists(path));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            try { Directory.Delete(Path.Combine(root, "Exports"), recursive: true); } catch (IOException) { }
        }
    }
}
