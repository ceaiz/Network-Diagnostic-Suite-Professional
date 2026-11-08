using ScottPlot;

namespace NetworkDiagnostic.Visualization;

/// <summary>Downsampling helpers that preserve the visual shape of long series.</summary>
public static class Downsampling
{
    /// <summary>
    /// Largest-Triangle-Three-Buckets (LTTB). Reduces a long series to roughly
    /// <paramref name="threshold"/> points while keeping peaks and troughs visible —
    /// plain index-stride decimation flattens spikes and misrepresents latency tests.
    /// </summary>
    public static IReadOnlyList<Coordinates> Lttb(IReadOnlyList<double> values, int threshold = 1500)
    {
        var count = values.Count;
        if (count <= 2 || threshold < 3 || count <= threshold)
            return [.. values.Select((v, i) => new Coordinates((double)i, v))];

        var sampled = new List<Coordinates>(threshold) { new(0, values[0]) };
        var every = (double)(count - 2) / (threshold - 2);
        var aIndex = 0;

        for (var bucket = 0; bucket < threshold - 2; bucket++)
        {
            var rangeStart = (int)Math.Floor((bucket + 1) * every) + 1;
            var rangeEnd = Math.Min((int)Math.Floor((bucket + 2) * every) + 1, count - 1);
            var nextStart = rangeEnd;
            var nextEnd = Math.Min((int)Math.Floor((bucket + 3) * every) + 1, count);

            double nextAvg = 0;
            for (var j = nextStart; j < nextEnd; j++) nextAvg += values[j];
            nextAvg = nextEnd > nextStart ? nextAvg / (nextEnd - nextStart) : values[Math.Min(nextStart, count - 1)];

            double maxArea = -1;
            var nextA = rangeStart;
            for (var j = rangeStart; j < rangeEnd; j++)
            {
                var area = TriangleArea(aIndex, values[aIndex], j, values[j], nextStart, nextEnd, nextAvg);
                if (area > maxArea) { maxArea = area; nextA = j; }
            }
            sampled.Add(new Coordinates(nextA, values[nextA]));
            aIndex = nextA;
        }

        sampled.Add(new Coordinates(count - 1, values[count - 1]));
        return sampled;
    }

    private static double TriangleArea(int ax, double ay, int bx, double by, int nextStart, int nextEnd, double nextAvg)
    {
        var cx = (nextStart + Math.Max(nextStart, nextEnd - 1)) / 2.0;
        return Math.Abs((ax - cx) * (by - ay) - (ax - bx) * (nextAvg - ay)) / 2.0;
    }
}
