using NetworkDiagnostic.Core.Statistics;
using Xunit;

namespace UnitTests;

public sealed class LttbDownsampleTests
{
    [Fact]
    public void Short_series_is_returned_unchanged()
    {
        double[] series = [1, 2, 3, 4, 5];
        Assert.Equal(series, Downsampling.Lttb(series, 10));
    }

    [Fact]
    public void Downsampled_series_has_requested_length_and_keeps_endpoints()
    {
        var series = new List<double>(10_000);
        for (var i = 0; i < 10_000; i++)
            series.Add(Math.Sin(i / 250.0) * 40 + (i % 997 == 0 ? 120 : 0)); // regular spikes to preserve
        var sampled = Downsampling.Lttb(series, 500);
        Assert.Equal(500, sampled.Count);
        Assert.Equal(series[0], sampled[0]);
        Assert.Equal(series[^1], sampled[^1]);
    }

    [Fact]
    public void Downsampling_preserves_prominent_peaks()
    {
        var series = new List<double>(2_000);
        for (var i = 0; i < 2_000; i++) series.Add(10);
        series[1_500] = 500; // single huge spike
        var sampled = Downsampling.Lttb(series, 100);
        Assert.Contains(500.0, sampled);
    }
}
