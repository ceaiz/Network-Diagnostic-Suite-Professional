using NetworkDiagnostic.Core.Time;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace PerformanceTests;

/// <summary>
/// Sanity-level performance gates (not micro-benchmarks): large chart buffers,
/// bulk measurement persistence and history queries must complete well under UI-noticeable times.
/// </summary>
public sealed class PerformanceSanityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-perf-" + Guid.NewGuid().ToString("N"));

    public PerformanceSanityTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void TimeSeriesBuffer_HandlesHighFrequencyWrites()
    {
        var buffer = new TimeSeriesBuffer(50_000);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Parallel.For(0, 500_000, i => buffer.Add(DateTimeOffset.UtcNow, i));
        watch.Stop();
        Assert.Equal(50_000, buffer.Count);
        Assert.True(watch.ElapsedMilliseconds < 10_000, $"500k writes took {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Database_BulkSampleInsert_AndQuery()
    {
        var db = new Database(Path.Combine(_root, "data.db"), NullLogger<Database>.Instance);
        await db.InitializeAsync();
        var sessions = new SessionRepository(db);
        var writer = new NetworkDiagnostic.Infrastructure.Repositories.MeasurementWriter(db);
        var sessionId = await sessions.CreateSessionAsync("perf", "monitor", null);

        var samples = Enumerable.Range(0, 5_000).Select(i => new NetworkDiagnostic.Domain.Models.MonitorSampleModel(
            DateTimeOffset.UtcNow.AddSeconds(i), 2 + i % 3, 10 + i % 20, i % 7 == 0 ? 5 : 0, 1 + i % 2,
            20 + i % 10, 200 + i % 50, true, i % 50 != 0, true, true)).ToList();

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await writer.SaveSamplesAsync(sessionId, samples);
        watch.Stop();
        Assert.True(watch.ElapsedMilliseconds < 30_000, $"Inserting 5000 samples took {watch.ElapsedMilliseconds} ms");

        var detail = await sessions.GetSessionDetailAsync(sessionId);
        Assert.Equal(5_000, detail!.MonitorSamples.Count);
    }
}
