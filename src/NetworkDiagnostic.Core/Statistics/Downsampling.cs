namespace NetworkDiagnostic.Core.Statistics;

/// <summary>
/// Largest-Triangle-Three-Buckets (LTTB) downsampling. Keeps visual shape far better than
/// naive decimation: peaks, drops and plateaus survive even at 100:1 reduction, so charts
/// render fast without lying about the data.
/// </summary>
public static class Downsampling
{
    /// <summary>Reduces <paramref name="values"/> to at most <paramref name="targetPoints"/> samples.</summary>
    public static IReadOnlyList<double> Lttb(IReadOnlyList<double> values, int targetPoints)
    {
        if (targetPoints < 3 || values.Count <= targetPoints) return values;
        var sampled = new double[targetPoints];

        // Always keep the first and last point.
        sampled[0] = values[0];
        sampled[^1] = values[^1];

        var bucketSize = (double)(values.Count - 2) / (targetPoints - 2);
        var selectedIndex = 0;

        for (var target = 1; target < targetPoints - 1; target++)
        {
            var bucketStart = (int)Math.Floor((target - 1) * bucketSize) + 1;
            var bucketEnd = (int)Math.Min(values.Count - 1, Math.Floor(target * bucketSize) + 1);
            var nextStart = (int)Math.Min(values.Count - 1, Math.Floor((target + 1) * bucketSize) + 1);
            var nextEnd = (int)Math.Min(values.Count - 1, Math.Floor((target + 2) * bucketSize) + 1);

            // Average of the NEXT bucket decides the triangle's third point.
            double nextAvg = 0;
            for (var i = nextStart; i < nextEnd; i++) nextAvg += values[i];
            nextAvg /= Math.Max(1, nextEnd - nextStart);

            double bestArea = -1;
            var bestIndex = bucketStart;
            for (var i = bucketStart; i < bucketEnd; i++)
            {
                // Triangle area between the previously selected point, the candidate and the next-bucket average.
                var x1 = selectedIndex; var y1 = values[selectedIndex];
                var x2 = i; var y2 = values[i];
                var x3 = nextStart; var y3 = nextAvg;
                var area = Math.Abs((x1 - x3) * (y2 - y1) - (x1 - x2) * (y3 - y1)) * 0.5;
                if (area > bestArea) { bestArea = area; bestIndex = i; }
            }
            sampled[target] = values[bestIndex];
            selectedIndex = bestIndex;
        }
        return sampled;
    }
}
