using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Settings;
using NetworkDiagnostic.Network;
using Xunit;

namespace NetworkDiagnostic.Tests;

/// <summary>
/// v2.5.0 Phase 0 (audit round 2, core scope): regression tests for the
/// cancellation-propagation, disposal, session-file and dashboard-teardown
/// fixes. Each test names the finding it guards.
/// </summary>
public sealed class AuditRound2CoreTests
{
    private static CancellationToken Cancelled()
    {
        var cts = new CancellationTokenSource();
        cts.Cancel();
        return cts.Token;
    }

    // ── Finding 1: caller cancellation must propagate, not become a
    //    "failed probe" result ─────────────────────────────────────────────

    [Fact]
    public async Task HttpProbe_CallerCancellation_Propagates()
    {
        var service = new HttpProbeService();
        // IP literal skips DNS; the connect attempt observes the token.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ProbeAsync("http://127.0.0.1:9/", 2000, Cancelled()));
    }

    [Fact]
    public async Task CertificateCheck_CallerCancellation_Propagates()
    {
        var service = new HttpProbeService();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.CheckCertificateAsync("127.0.0.1", 443, 2000, Cancelled()));
    }

    [Fact]
    public async Task BandwidthTest_CallerCancellation_Propagates()
    {
        var service = new BandwidthTestService();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.RunAsync(1, Cancelled()));
    }

    [Fact]
    public async Task Whois_CallerCancellation_Propagates()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => WhoisService.QueryAsync("example.com", 2000, Cancelled()));
    }

    // ── Finding 2: EncryptedDnsResolver disposes only the client it owns ──

    private sealed class OkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) });
    }

    [Fact]
    public async Task EncryptedDnsResolver_Dispose_LeavesInjectedClientAlive()
    {
        var http = new HttpClient(new OkHandler());
        var resolver = new EncryptedDnsResolver(http);
        resolver.Dispose();
        resolver.Dispose(); // idempotent
        // The injected client is the caller's: it must still work.
        using var response = await http.GetAsync("http://127.0.0.1/", CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        http.Dispose();
    }

    [Fact]
    public void EncryptedDnsResolver_OwnedClient_DisposeIsIdempotent()
    {
        var resolver = new EncryptedDnsResolver();
        var ex = Record.Exception(() => { resolver.Dispose(); resolver.Dispose(); });
        Assert.Null(ex);
    }

    // ── Finding 5: a disposed dashboard server cannot restart ─────────────

    [Fact]
    public void DashboardServer_StartAfterDispose_Throws()
    {
        var server = new DashboardHttpServer(new DashboardServerOptions
        {
            Port = 0, RequireToken = false, Html = "<html/>",
            SnapshotProvider = _ => Task.FromResult<object?>(null)
        });
        server.Dispose();
        Assert.Throws<ObjectDisposedException>(() => server.Start());
        server.Dispose(); // still idempotent
    }

    // ── Finding 6: settings saves leave no temp files behind and the last
    //    writer's content wins, across two service instances ─────────────

    [Fact]
    public void Settings_TwoInstances_SequentialSaves_LeaveNoTempFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ndsp-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var first = new JsonSettingsService(dir);
            var second = new JsonSettingsService(dir);
            var settings = first.Current;
            settings.PingTimeoutMs = 4321;
            first.Save(settings);
            settings.PingTimeoutMs = 9876;
            second.Save(settings);
            Assert.Equal(9876, new JsonSettingsService(dir).Current.PingTimeoutMs);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ── Finding 15: a faulted database initialization is retried, not
    //    cached forever ────────────────────────────────────────────────────

    [Fact]
    public async Task Database_FaultedInitialization_IsRetriedOnNextCall()
    {
        var root = Path.Combine(Path.GetTempPath(), "ndsp-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "test.db");
        // A directory where the database file should be: opening it faults.
        Directory.CreateDirectory(dbPath);
        var database = new Database(dbPath, NullLogger<Database>.Instance);
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => database.StartInitialization());
            // Fix the cause; the next call must retry instead of rethrowing
            // the cached fault for the life of the process.
            Directory.Delete(dbPath);
            await database.StartInitialization();
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
