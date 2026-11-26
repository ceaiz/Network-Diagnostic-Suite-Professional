namespace NetworkDiagnostic.Core.Statistics;

/// <summary>One persisted speed-test sample, flattened for charting.</summary>
public sealed record SpeedTestSample(DateTimeOffset TimestampUtc, double? DownloadMbps, double? UploadMbps);

/// <summary>Chart-ready speed-test series: raw download/upload points plus a weekly-average line.</summary>
public sealed record SpeedTestChartSeries(
    IReadOnlyList<(DateTimeOffset Time, double Value)> Download,
    IReadOnlyList<(DateTimeOffset Time, double Value)> Upload,
    IReadOnlyList<(DateTimeOffset Time, double Value)> WeeklyAverageDownload,
    IReadOnlyList<(DateTimeOffset Time, double Value)> WeeklyAverageUpload);

/// <summary>
/// Pure speed-test history chart math (v2.6.0, Phase 3 item 8). The weekly
/// average is a trailing 7-day mean: for each sample, the mean of all samples
/// of the same direction in (t-7d, t]. Failed runs (null value) are skipped.
/// </summary>
public static class SpeedTestChartData
{
    public static SpeedTestChartSeries Build(IEnumerable<SpeedTestSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var ordered = samples.OrderBy(s => s.TimestampUtc).ToList();
        return new SpeedTestChartSeries(
            Points(ordered, s => s.DownloadMbps),
            Points(ordered, s => s.UploadMbps),
            WeeklyAverage(ordered, s => s.DownloadMbps),
            WeeklyAverage(ordered, s => s.UploadMbps));
    }

    private static List<(DateTimeOffset, double)> Points(
        List<SpeedTestSample> ordered, Func<SpeedTestSample, double?> pick) =>
        [.. ordered.Where(s => pick(s).HasValue).Select(s => (s.TimestampUtc, pick(s)!.Value))];

    private static List<(DateTimeOffset, double)> WeeklyAverage(
        List<SpeedTestSample> ordered, Func<SpeedTestSample, double?> pick)
    {
        var result = new List<(DateTimeOffset, double)>();
        var window = new Queue<(DateTimeOffset Time, double Value)>();
        var sum = 0.0;
        foreach (var sample in ordered)
        {
            if (pick(sample) is not { } value) continue;
            window.Enqueue((sample.TimestampUtc, value));
            sum += value;
            var cutoff = sample.TimestampUtc.AddDays(-7);
            while (window.Count > 0 && window.Peek().Time <= cutoff)
                sum -= window.Dequeue().Value;
            result.Add((sample.TimestampUtc, sum / window.Count));
        }
        return result;
    }
}
