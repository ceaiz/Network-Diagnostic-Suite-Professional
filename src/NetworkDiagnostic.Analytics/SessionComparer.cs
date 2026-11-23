using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Analytics;

/// <summary>One metric row in a two-session comparison table.</summary>
public sealed record ComparisonRow(string Metric, string ValueA, string ValueB, string Difference, bool IsKeyMetric)
{
    public string DifferenceColor => IsKeyMetric
        ? Difference.StartsWith('+') ? "#37B26C" : Difference.StartsWith('-') ? "#D95757" : "#93A5BC"
        : "#93A5BC";
}

/// <summary>
/// Builds the side-by-side metric comparison of two stored sessions (e.g. a network measured
/// with and without a VPN). Pure function over two <see cref="SessionDetail"/> snapshots —
/// unit-testable and free of UI concerns.
/// </summary>
public static class SessionComparer
{
    public static IEnumerable<ComparisonRow> Compare(SessionDetail a, SessionDetail b)
    {
        double? avgLatA = Avg(a.PingResults.Select(p => p.Statistics.AverageMs));
        double? avgLatB = Avg(b.PingResults.Select(p => p.Statistics.AverageMs));
        double? lossA = Avg(a.PingResults.Select(p => (double?)p.Statistics.PacketLossPercent));
        double? lossB = Avg(b.PingResults.Select(p => (double?)p.Statistics.PacketLossPercent));
        double? jitterA = Avg(a.PingResults.Select(p => p.Statistics.JitterMs));
        double? jitterB = Avg(b.PingResults.Select(p => p.Statistics.JitterMs));
        double? dnsA = Avg(a.DnsResults.Select(d => (double?)d.ElapsedMs));
        double? dnsB = Avg(b.DnsResults.Select(d => (double?)d.ElapsedMs));
        double? httpA = Avg(a.HttpResults.Select(h => (double?)h.TotalMs));
        double? httpB = Avg(b.HttpResults.Select(h => (double?)h.TotalMs));
        double? bwDownA = a.Bandwidth?.DownloadMbps, bwDownB = b.Bandwidth?.DownloadMbps;
        double? bwUpA = a.Bandwidth?.UploadMbps, bwUpB = b.Bandwidth?.UploadMbps;
        double? samplesLatA = Avg(a.MonitorSamples.Where(s => s.InternetMs.HasValue).Select(s => s.InternetMs));
        double? samplesLatB = Avg(b.MonitorSamples.Where(s => s.InternetMs.HasValue).Select(s => s.InternetMs));
        double? availA = a.MonitorSamples.Count == 0 ? null : a.MonitorSamples.Count(s => s.InternetUp) * 100.0 / a.MonitorSamples.Count;
        double? availB = b.MonitorSamples.Count == 0 ? null : b.MonitorSamples.Count(s => s.InternetUp) * 100.0 / b.MonitorSamples.Count;

        yield return new ComparisonRow("Quality score", a.Session.QualityScore?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "—", b.Session.QualityScore?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "—", ScoreDelta(a.Session.QualityScore, b.Session.QualityScore), true);
        yield return new ComparisonRow("Avg ping latency (ms)", F(avgLatA), F(avgLatB), Delta(avgLatA, avgLatB, "ms", lowerBetter: true), false);
        yield return new ComparisonRow("Avg packet loss (%)", F(lossA), F(lossB), Delta(lossA, lossB, "%", lowerBetter: true), false);
        yield return new ComparisonRow("Avg jitter (ms)", F(jitterA), F(jitterB), Delta(jitterA, jitterB, "ms", lowerBetter: true), false);
        yield return new ComparisonRow("Avg DNS time (ms)", F(dnsA), F(dnsB), Delta(dnsA, dnsB, "ms", lowerBetter: true), false);
        yield return new ComparisonRow("Avg HTTP total (ms)", F(httpA), F(httpB), Delta(httpA, httpB, "ms", lowerBetter: true), false);
        yield return new ComparisonRow("Download (Mbps)", F(bwDownA), F(bwDownB), Delta(bwDownA, bwDownB, "Mbps", lowerBetter: false), false);
        yield return new ComparisonRow("Upload (Mbps)", F(bwUpA), F(bwUpB), Delta(bwUpA, bwUpB, "Mbps", lowerBetter: false), false);
        yield return new ComparisonRow("Monitoring availability (%)", F(availA), F(availB), Delta(availA, availB, "%", lowerBetter: false), false);
        yield return new ComparisonRow("Monitoring avg latency (ms)", F(samplesLatA), F(samplesLatB), Delta(samplesLatA, samplesLatB, "ms", lowerBetter: true), false);
        yield return new ComparisonRow("Pings recorded", a.PingResults.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), b.PingResults.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), "", false);
        yield return new ComparisonRow("DNS queries recorded", a.DnsResults.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), b.DnsResults.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), "", false);
        yield return new ComparisonRow("Traceroutes", a.Traceroutes.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), b.Traceroutes.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), "", false);
        yield return new ComparisonRow("Events", a.Events.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), b.Events.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), "", false);
        yield return new ComparisonRow("Monitoring samples", a.MonitorSamples.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), b.MonitorSamples.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), "", false);
    }

    private static double? Avg(IEnumerable<double?> values)
    {
        var list = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
        return list.Count == 0 ? null : list.Average();
    }

    private static string F(double? v) => v.HasValue ? v.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "—";

    private static string ScoreDelta(int? a, int? b) => a.HasValue && b.HasValue ? $"{(b - a >= 0 ? "+" : "")}{b - a}" : "";

    private static string Delta(double? a, double? b, string unit, bool lowerBetter)
    {
        if (a is null || b is null) return "";
        var diff = b.Value - a.Value;
        if (Math.Abs(diff) < 0.05) return "≈ same";
        var better = lowerBetter ? diff < 0 : diff > 0;
        return $"{(diff >= 0 ? "+" : "")}{diff:F1} {unit} {(better ? "(better)" : "(worse)")}";
    }
}
