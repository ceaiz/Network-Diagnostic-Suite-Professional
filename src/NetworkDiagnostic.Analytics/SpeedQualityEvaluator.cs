using System.Globalization;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Analytics;

/// <summary>One successful speed-test measurement for baseline purposes (v2.2.0).
/// Aligned with Infrastructure's persisted speedtest_results shape
/// (timestamp + download/upload Mbps); defined here because Analytics does not
/// (and should not) reference Infrastructure.</summary>
public sealed record SpeedTestPoint(DateTimeOffset TimeUtc, double DownloadMbps, double UploadMbps);

/// <summary>Pure ISP quality-drop evaluator (v2.2.0, in Analytics — it references
/// Core for SpeedTestSettings and Domain for NetworkEvent, which is everything
/// it needs).</summary>
public static class SpeedQualityEvaluator
{
    public static NetworkEvent? Evaluate(IReadOnlyList<SpeedTestPoint> previousSuccessful, SpeedTestPoint current, SpeedTestSettings settings)
    {
        ArgumentNullException.ThrowIfNull(previousSuccessful);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.BaselineAlertEnabled) return null;

        var sampleCount = Math.Clamp(settings.BaselineSampleCount, 2, 50);
        var previous = previousSuccessful
            .Where(p => p is not null && (p.DownloadMbps > 0 || p.UploadMbps > 0))
            .OrderByDescending(p => p.TimeUtc)
            .Take(sampleCount)
            .ToList();
        if (previous.Count < 2) return null;
        if (current.DownloadMbps <= 0 && current.UploadMbps <= 0) return null;

        var threshold = Math.Clamp(settings.BaselineDropThresholdPercent, 5, 90);
        double baseDown = Median(previous.Select(p => p.DownloadMbps));
        double baseUp = Median(previous.Select(p => p.UploadMbps));

        double downDrop = baseDown > 0 && current.DownloadMbps > 0 ? (baseDown - current.DownloadMbps) / baseDown * 100 : 0;
        double upDrop = baseUp > 0 && current.UploadMbps > 0 ? (baseUp - current.UploadMbps) / baseUp * 100 : 0;

        // A leg that measured 0 is a failed leg, not a 100% drop — it is excluded above.
        // If current leg is 0 while baseline >0, treat as not evaluable for that direction.
        if (current.DownloadMbps <= 0) downDrop = 0;
        if (current.UploadMbps <= 0) upDrop = 0;

        var worst = Math.Max(downDrop, upDrop);
        if (worst < threshold) return null;

        var isDown = downDrop >= upDrop;
        var direction = isDown ? "download" : "upload";
        var drop = isDown ? downDrop : upDrop;
        var baseline = isDown ? baseDown : baseUp;
        var nowValue = isDown ? current.DownloadMbps : current.UploadMbps;
        var msg = string.Create(CultureInfo.InvariantCulture,
            $"ISP quality drop: {direction} {drop:F0}% below baseline ({nowValue:F1} Mbps vs median {baseline:F1} Mbps).");
        var evidence = string.Create(CultureInfo.InvariantCulture,
            $"Download: {current.DownloadMbps:F1} Mbps (baseline median {baseDown:F1}, drop {downDrop:F0}%). Upload: {current.UploadMbps:F1} Mbps (baseline median {baseUp:F1}, drop {upDrop:F0}%). Baseline from {previous.Count} previous successful runs; threshold {threshold:F0}%.");
        return new NetworkEvent(current.TimeUtc, EventCategory.Bandwidth, EventSeverity.Warning,
            "speedtest", msg, evidence);
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Where(v => v > 0).OrderBy(v => v).ToList();
        if (sorted.Count == 0) return 0;
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }
}
