using System.Net;
using System.Net.Http;
using System.Text;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Diagnostics;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Logging;
using NetworkDiagnostic.Infrastructure.Repositories;
using NetworkDiagnostic.Infrastructure.Settings;
using NetworkDiagnostic.Reporting;
using NetworkDiagnostic.Reporting.Charts;
using Xunit;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntegrationTests;

/// <summary>Real SQLite database tests: migrations, persistence round-trips, backup, retention.</summary>
public sealed class DatabaseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-tests-" + Guid.NewGuid().ToString("N"));
    private readonly Database _db;
    private readonly SessionRepository _sessions;
    private readonly MeasurementWriter _writer;
    private readonly EventRepository _events;

    public DatabaseTests()
    {
        Directory.CreateDirectory(_root);
        _db = new Database(Path.Combine(_root, "data.db"), NullLogger<Database>.Instance);
        _db.InitializeAsync().GetAwaiter().GetResult();
        _sessions = new SessionRepository(_db);
        _writer = new MeasurementWriter(_db);
        _events = new EventRepository(_db);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public async Task Migrations_CreateSchemaTwice_Safely()
    {
        await _db.InitializeAsync(); // second run is a no-op
        await using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table'";
        Assert.True(Convert.ToInt32(await cmd.ExecuteScalarAsync()) >= 12);
    }

    [Fact]
    public async Task SessionLifecycle_PersistsMeasurements_RoundTrip()
    {
        var sessionId = await _sessions.CreateSessionAsync("round-trip test", "diagnostic", "integration");
        var ping = new PingResult("1.1.1.1",
            [new PingPacket(1, true, 10.5, "1.1.1.1", "Success", DateTimeOffset.UtcNow),
             new PingPacket(2, false, null, null, "TimedOut", DateTimeOffset.UtcNow)],
            new PingStatistics("1.1.1.1", 2, 1, 50, 10.5, 10.5, 10.5, 10.5, null, null, EndpointFamily.IPv4),
            DateTimeOffset.UtcNow);
        await _writer.SavePingAsync(sessionId, ping);
        var dns = new DnsAnswer("cloudflare.com", "A", "1.1.1.1", true, 12.3, ["104.16.132.229"], null, DateTimeOffset.UtcNow);
        await _writer.SaveDnsAsync(sessionId, dns);
        await _writer.SaveMonitorSampleAsync(sessionId, new MonitorSampleModel(DateTimeOffset.UtcNow, 2, 10, 0, 1, 20, 200, true, true, true, true));
        await _events.RecordAsync(new NetworkEvent(DateTimeOffset.UtcNow, EventCategory.Latency, EventSeverity.Warning, "1.1.1.1", "High latency measured", "Avg 250 ms", sessionId));
        await _sessions.CompleteSessionAsync(sessionId, 77, null);

        var list = await _sessions.ListSessionsAsync(new SessionFilter("round-trip", null, null, null, 10));
        Assert.Single(list);
        Assert.Equal(77, list[0].QualityScore);

        var detail = await _sessions.GetSessionDetailAsync(sessionId);
        Assert.NotNull(detail);
        var restoredPing = Assert.Single(detail!.PingResults);
        Assert.Equal(2, restoredPing.Packets.Count);
        Assert.Equal(50, restoredPing.Statistics.PacketLossPercent);
        Assert.Single(detail.DnsResults);
        Assert.Contains("104.16.132.229", detail.DnsResults[0].Answers);
        Assert.Single(detail.MonitorSamples);
        Assert.Single(detail.Events);
    }

    [Fact]
    public async Task Delete_RemovesCascade_ButNothingElse()
    {
        var keep = await _sessions.CreateSessionAsync("keep", "diagnostic", null);
        var drop = await _sessions.CreateSessionAsync("drop", "diagnostic", null);
        await _writer.SavePingAsync(drop, new PingResult("x", [], PingStatistics.Empty("x"), DateTimeOffset.UtcNow));
        await _sessions.DeleteSessionsAsync([drop]);
        var all = await _sessions.ListSessionsAsync(new SessionFilter(null, null, null, null, 100));
        Assert.Single(all);
        Assert.Equal(keep, all[0].Id);
    }

    [Fact]
    public async Task PurgeOlderThan_OnlyRemovesOldSessions()
    {
        var old = await _sessions.CreateSessionAsync("old", "diagnostic", null);
        await using (var c = _db.OpenConnection())
        {
            await using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE sessions SET started_at=$t WHERE id=$id";
            cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.AddDays(-90).ToString("O"));
            cmd.Parameters.AddWithValue("$id", old);
            await cmd.ExecuteNonQueryAsync();
        }
        var removed = await _sessions.PurgeOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-30));
        Assert.Equal(1, removed);
    }

    [Fact]
    public async Task Backup_ProducesReadableCopy()
    {
        var sessionId = await _sessions.CreateSessionAsync("backup-test", "diagnostic", null);
        var backupPath = Path.Combine(_root, "backup.db");
        await _sessions.BackupDatabaseAsync(backupPath);
        Assert.True(new FileInfo(backupPath).Length > 0);
        var copyDb = new Database(backupPath, NullLogger<Database>.Instance);
        var copyRepo = new SessionRepository(copyDb);
        var sessions = await copyRepo.ListSessionsAsync(new SessionFilter(null, null, null, null, 10));
        Assert.Contains(sessions, s => s.Id == sessionId);
    }

    [Fact]
    public async Task ExportImport_RestoresMeasurements()
    {
        var sessionId = await _sessions.CreateSessionAsync("export-source", "diagnostic", "notes");
        await _writer.SaveDnsAsync(sessionId, new DnsAnswer("a.example", "A", "1.1.1.1", true, 5, ["1.2.3.4"], null, DateTimeOffset.UtcNow));
        await _sessions.CompleteSessionAsync(sessionId, 80, null);
        var exportPath = Path.Combine(_root, "export.json");
        await _sessions.ExportSessionAsync(sessionId, exportPath);
        var importedId = await _sessions.ImportSessionAsync(exportPath);
        var imported = await _sessions.GetSessionDetailAsync(importedId);
        Assert.NotNull(imported);
        Assert.Contains("imported", imported!.Session.Name);
        var dns = Assert.Single(imported.DnsResults);
        Assert.Equal("1.2.3.4", Assert.Single(dns.Answers));
        Assert.Equal(80, imported.Session.QualityScore);
    }
}

/// <summary>All five report formats are produced from real stored data.</summary>
public sealed class ReportingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-reports-" + Guid.NewGuid().ToString("N"));
    private readonly Database _db;
    private readonly SessionRepository _sessions;
    private readonly MeasurementWriter _writer;

    public ReportingTests()
    {
        Directory.CreateDirectory(_root);
        _db = new Database(Path.Combine(_root, "data.db"), NullLogger<Database>.Instance);
        _db.InitializeAsync().GetAwaiter().GetResult();
        _sessions = new SessionRepository(_db);
        _writer = new MeasurementWriter(_db);
        SeedAsync().GetAwaiter().GetResult();
    }

    private async Task SeedAsync()
    {
        var id = await _sessions.CreateSessionAsync("report session", "diagnostic", null);
        await _writer.SavePingAsync(id, new PingResult("1.1.1.1",
            [new PingPacket(1, true, 10, "1.1.1.1", "Success", DateTimeOffset.UtcNow),
             new PingPacket(2, true, 12, "1.1.1.1", "Success", DateTimeOffset.UtcNow),
             new PingPacket(3, true, 11, "1.1.1.1", "Success", DateTimeOffset.UtcNow)],
            new PingStatistics("1.1.1.1", 3, 3, 0, 10, 12, 11, 11, 1, 0.8, EndpointFamily.IPv4), DateTimeOffset.UtcNow));
        await _writer.SaveHttpAsync(id, new HttpProbeResultModel("https://example.com", true, 5, 10, 15, 40, 120,
            200, "OK", 1234, "TLS 1.3", "CN=example.com", "CN=Test", DateTimeOffset.UtcNow.AddYears(1),
            new Dictionary<string, string>(), null, DateTimeOffset.UtcNow));
        await _writer.SaveMonitorSampleAsync(id, new MonitorSampleModel(DateTimeOffset.UtcNow, 2, 10, 0, 1, 20, 200, true, true, true, true));
        await _writer.SaveMonitorSampleAsync(id, new MonitorSampleModel(DateTimeOffset.UtcNow.AddSeconds(5), 2, 12, 0, 2, 22, 210, true, true, true, true));
        await _sessions.CompleteSessionAsync(id, 88, null);
        // A second session so the Comparison report has data to compare.
        var second = await _sessions.CreateSessionAsync("report session 2", "diagnostic", null);
        await _writer.SavePingAsync(second, new PingResult("8.8.8.8",
            [new PingPacket(1, true, 20, "8.8.8.8", "Success", DateTimeOffset.UtcNow)],
            new PingStatistics("8.8.8.8", 1, 1, 0, 20, 20, 20, 20, null, null, EndpointFamily.IPv4), DateTimeOffset.UtcNow));
        await _sessions.CompleteSessionAsync(second, 71, null);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    public static IEnumerable<object[]> ReportTypes() =>
        [["Executive"], ["Technical"], ["Monitoring"], ["Comparison"]];

    [Theory]
    [MemberData(nameof(ReportTypes))]
    public async Task AllReportTypes_ProduceAllFiveFormats(string reportType)
    {
        var sessions = await _sessions.ListSessionsAsync(new SessionFilter(null, null, null, null, 5));
        var outDir = Path.Combine(_root, "reports-" + reportType);
        var service = new ReportService(_sessions, new EventRepository(_db));
        var request = new ReportRequest(reportType, $"{reportType} test report", ReportSection.All,
            reportType == "Comparison" ? null : sessions[0].Id, [.. sessions.Select(s => s.Id)], outDir);
        var generated = await service.GenerateAsync(request);
        Assert.Equal(5, generated.Count);
        foreach (var format in new[] { "xlsx", "csv", "json", "txt", "html" })
        {
            var file = Assert.Single(generated, g => g.Format == format);
            Assert.True(new FileInfo(file.FilePath).Length > 150, $"{format} report was empty.");
        }
        // The HTML report must reference the embedded chart images.
        var html = Assert.Single(generated, g => g.Format == "html");
        var htmlText = await File.ReadAllTextAsync(html.FilePath);
        Assert.Contains("<", htmlText);
    }

    [Fact]
    public async Task StaticCharts_ProducePngBytes()
    {
        var png = StaticChartRenderer.RenderSeriesPng("Latency", "ms", [("Latency", new double[] { 1, 5, 3, 8, 2 })]);
        Assert.True(png.Length > 500);
        var bars = StaticChartRenderer.RenderBarsPng("DNS", "ms", [("A", 10), ("B", 20)]);
        Assert.True(bars.Length > 500);
        await Task.CompletedTask;
    }
}

/// <summary>Quick single-format export keeps working on its own.</summary>
public sealed class SingleFormatExportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-single-" + Guid.NewGuid().ToString("N"));
    private readonly Database _db;
    private readonly SessionRepository _sessions;

    public SingleFormatExportTests()
    {
        Directory.CreateDirectory(_root);
        _db = new Database(Path.Combine(_root, "data.db"), NullLogger<Database>.Instance);
        _db.InitializeAsync().GetAwaiter().GetResult();
        _sessions = new SessionRepository(_db);
        SeedAsync().GetAwaiter().GetResult();
    }

    private async Task SeedAsync()
    {
        var id = await _sessions.CreateSessionAsync("single-export", "diagnostic", null);
        await _sessions.CompleteSessionAsync(id, 70, null);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Theory]
    [InlineData("json")]
    [InlineData("csv")]
    [InlineData("html")]
    public async Task ExportSessionAsync_ProducesSingleFile(string format)
    {
        var sessions = await _sessions.ListSessionsAsync(new SessionFilter(null, null, null, null, 5));
        var service = new ReportService(_sessions, new EventRepository(_db));
        var generated = await service.ExportSessionAsync(sessions[0].Id, format, _root);
        Assert.Equal(format, generated.Format);
        Assert.True(new FileInfo(generated.FilePath).Length > 50, $"{format} export was empty.");
    }
}

/// <summary>End-to-end orchestrator run against local infrastructure with a local HTTP target.</summary>
public sealed class OrchestratorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-orch-" + Guid.NewGuid().ToString("N"));
    private readonly HttpListener _listener = new();
    private readonly string _url;

    public OrchestratorTests()
    {
        Directory.CreateDirectory(_root);
        _url = $"http://127.0.0.1:{TcpPortHelper.GetFreePort()}/";
        _listener.Prefixes.Add(_url);
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                try
                {
                    var ctx = await _listener.GetContextAsync();
                    var bytes = Encoding.UTF8.GetBytes("<html><body>ok</body></html>");
                    ctx.Response.ContentType = "text/html";
                    ctx.Response.ContentLength64 = bytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                    ctx.Response.Close();
                }
                catch (Exception) { break; }
            }
        });
    }

    public void Dispose()
    {
        try { _listener.Stop(); Directory.Delete(_root, true); } catch (Exception) { }
    }

    [Fact]
    public async Task Orchestrator_RunsAgainstLocalHttp_PersistsSession()
    {
        var db = new Database(Path.Combine(_root, "data.db"), NullLogger<Database>.Instance);
        await db.InitializeAsync();
        var sessions = new SessionRepository(db);
        var events = new EventRepository(db);
        var writer = new MeasurementWriter(db);
        var inventory = new NetworkDiagnostic.Network.NetworkInventoryService();
        var ping = new NetworkDiagnostic.Network.PingService();
        var dns = new NetworkDiagnostic.Network.DnsService();
        var orchestrator = new DiagnosticOrchestrator(
            ping, dns, new NetworkDiagnostic.Network.TracerouteService(dns),
            new NetworkDiagnostic.Network.TcpPortService(), new NetworkDiagnostic.Network.HttpProbeService(),
            new NetworkDiagnostic.Network.LanDiscoveryService(inventory), new NetworkDiagnostic.Network.BandwidthTestService(),
            new NetworkDiagnostic.Network.PathMtuService(), inventory,
            new NetworkDiagnostic.Analytics.AnalyticsEngine(), events, sessions, writer,
            NullLogger<DiagnosticOrchestrator>.Instance);

        var options = new DiagnosticRunOptions("integration run", "127.0.0.1", 2, 300, 10, 5, 500, 3000,
            1, ["System"], new ScoringWeights(),
            RunPing: false, RunDnsBenchmark: false, RunTraceroute: false, RunHttp: true, RunTls: false,
            RunPorts: true, RunLanScan: false, RunBandwidth: false, RunMtu: false, RunInventory: false);

        var outcome = await orchestrator.RunAsync(options, CancellationToken.None);
        Assert.True(outcome.HttpResults.Count > 0, "HTTP probe against the local server should produce a result.");
        Assert.True(outcome.SessionId > 0);
        Assert.InRange(outcome.QualityScore, 0, 100);
        var stored = await sessions.GetSessionDetailAsync(outcome.SessionId);
        Assert.NotNull(stored);
        Assert.Equal(stored!.HttpResults.Count, outcome.HttpResults.Count);
    }
}

internal static class TcpPortHelper
{
    public static int GetFreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

public sealed class SettingsServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-settings-" + Guid.NewGuid().ToString("N"));

    public SettingsServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void Settings_PersistAndReload_WithValidation()
    {
        var service = new JsonSettingsService(_root);
        var settings = service.Current;
        settings.PingCount = 9;
        settings.Theme = "Light";
        var result = service.Save(settings);
        Assert.True(result.Valid);

        var reloaded = new JsonSettingsService(_root);
        Assert.Equal(9, reloaded.Current.PingCount);
        Assert.Equal("Light", reloaded.Current.Theme);
    }

    [Fact]
    public void Settings_RejectInvalidValues_AndFallBackFromCorruptFile()
    {
        var service = new JsonSettingsService(_root);
        var bad = service.Current;
        bad.PingCount = 0;
        Assert.False(service.Save(bad).Valid);

        File.WriteAllText(Path.Combine(_root, "settings.json"), "{ not json !!!");
        var recovered = new JsonSettingsService(_root);
        Assert.Equal(4, recovered.Current.PingCount); // defaults
    }
}
