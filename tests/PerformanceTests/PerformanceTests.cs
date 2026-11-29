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

public sealed class ChartPanelModelBudgetTests
{
    /// <summary>
    /// v3.0.0 (§3.4): the shared chart model's build budget — the
    /// presentation layer rebuilds the model on every chart update,
    /// so building it from 500 / 1,000 / 10,000 raw points (with
    /// gaps and smoothing active) must stay far inside the 1 s chart
    /// tick. Budget: median of 3 builds < 250 ms at 10,000 points on
    /// CI hardware (sandbox-measured baseline is recorded in
    /// docs/TESTING.md). The bound is a sanity gate, not a
    /// micro-benchmark.
    /// </summary>
    [Theory]
    [InlineData(500)]
    [InlineData(1_000)]
    [InlineData(10_000)]
    public void Model_build_stays_inside_the_budget(int points)
    {
        var raw = new List<NetworkDiagnostic.Core.Presentation.ChartPoint>(points);
        for (var i = 0; i < points; i++)
            raw.Add(new NetworkDiagnostic.Core.Presentation.ChartPoint(i * 10, i % 97 == 0 ? null : 50 + 40 * Math.Sin(i / 25.0)));
        var spec = new NetworkDiagnostic.Core.Presentation.ChartSeriesSpec(
            "s", "S", "#5B9BD5", NetworkDiagnostic.Core.Presentation.ChartSeriesKind.Line, raw);
        var options = new NetworkDiagnostic.Core.Presentation.ChartPanelOptions(NonNegativeY: true);

        NetworkDiagnostic.Core.Presentation.ChartPanelModel.Build([spec], options); // warmup
        var times = new long[3];
        for (var run = 0; run < 3; run++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var model = NetworkDiagnostic.Core.Presentation.ChartPanelModel.Build([spec], options);
            watch.Stop();
            Assert.False(model.IsEmpty);
            times[run] = watch.ElapsedMilliseconds;
        }
        Array.Sort(times);
        Assert.True(times[1] < 250, $"model build for {points} points: median {times[1]} ms (budget 250 ms)");
    }
}
