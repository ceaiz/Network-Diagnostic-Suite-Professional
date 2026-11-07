namespace NetworkDiagnostic.Core.Statistics;

public static class Statistics
{
    public static double? Min(IReadOnlyList<double> v) => v.Count == 0 ? null : v.Min();
    public static double? Max(IReadOnlyList<double> v) => v.Count == 0 ? null : v.Max();
    public static double? Average(IReadOnlyList<double> v) => v.Count == 0 ? null : v.Average();

    public static double? Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return null;
        var sorted = values.Order().ToArray();
        return sorted.Length % 2 == 0
            ? (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2.0
            : sorted[sorted.Length / 2];
    }

    /// <summary>Mean absolute difference between consecutive samples (classic jitter estimate).</summary>
    public static double? Jitter(IReadOnlyList<double> values)
    {
        if (values.Count < 2) return null;
        double sum = 0;
        for (var i = 1; i < values.Count; i++) sum += Math.Abs(values[i] - values[i - 1]);
        return sum / (values.Count - 1);
    }

    public static double? StandardDeviation(IReadOnlyList<double> values)
    {
        if (values.Count < 2) return null;
        var avg = values.Average();
        return Math.Sqrt(values.Sum(v => (v - avg) * (v - avg)) / values.Count);
    }

    public static double LossPercent(int sent, int received) => sent <= 0 ? 0 : Math.Round((sent - received) * 100.0 / sent, 2);

    /// <summary>Stability 0-100 derived from loss, jitter and relative latency variance.</summary>
    public static double StabilityPercent(double? lossPercent, double? jitterMs, double? averageMs)
    {
        var lossPenalty = Math.Clamp((lossPercent ?? 0) * 4, 0, 60);
        var jitterPenalty = Math.Clamp((jitterMs ?? 0) * 1.2, 0, 25);
        var variancePenalty = averageMs is > 0 ? Math.Clamp((jitterMs ?? 0) / averageMs.Value * 100, 0, 15) : 0;
        return Math.Clamp(100 - lossPenalty - jitterPenalty - variancePenalty, 0, 100);
    }
}
