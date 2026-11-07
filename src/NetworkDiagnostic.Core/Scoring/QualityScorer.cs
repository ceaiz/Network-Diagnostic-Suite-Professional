using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Core.Scoring;

/// <summary>
/// Documented 0-100 scoring. Each component formula is fixed and explained in its
/// Formula property; weights are normalized across components that actually have data.
/// </summary>
public sealed class QualityScorer : IQualityScorer
{
    public (int Score, IReadOnlyList<QualityComponentScore> Components) Score(
        Core.Abstractions.SessionAnalysisInput input, ScoringWeights weights)
    {
        var latency = BestPingAverage(input.PingResults) ?? LastMonitorLatency(input.MonitorSamples);
        var loss = BestPingLoss(input.PingResults) ?? LastMonitorLoss(input.MonitorSamples);
        var jitter = BestPingJitter(input.PingResults) ?? LastMonitorJitter(input.MonitorSamples);
        var dns = FastestSuccessfulDns(input.DnsResults);
        var internetUp = input.MonitorSamples.Count > 0
            ? input.MonitorSamples.Count(s => s.InternetUp) * 100.0 / input.MonitorSamples.Count
            : (input.PingResults.Count > 0
                ? input.PingResults.Count(p => p.Statistics.Received > 0) * 100.0 / input.PingResults.Count
                : (double?)null);

        var components = new List<QualityComponentScore>();
        void Add(string name, double? score, double weight, string formula)
        {
            if (score.HasValue) components.Add(new QualityComponentScore(name, Math.Clamp(score.Value, 0, 100), weight, 0, formula));
        }

        Add("Latency", latency.HasValue ? Math.Clamp(100 - Math.Max(0, latency.Value - 10) * 0.5, 0, 100) : null, weights.Latency,
            "100 at ≤10 ms, minus 0.5 points per additional ms");
        Add("Packet loss", loss.HasValue ? Math.Clamp(100 - loss.Value * 4, 0, 100) : null, weights.PacketLoss,
            "100 minus 4 points per percent of loss");
        Add("Jitter", jitter.HasValue ? Math.Clamp(100 - jitter.Value * 2, 0, 100) : null, weights.Jitter,
            "100 minus 2 points per ms of jitter");
        if (loss.HasValue || jitter.HasValue)
            Add("Stability", NetworkDiagnostic.Core.Statistics.Statistics.StabilityPercent(loss, jitter, latency), weights.Stability,
                "100 minus penalties for loss (×4), jitter (×1.2) and relative variance");
        Add("DNS", dns.HasValue ? Math.Clamp(100 - Math.Max(0, dns.Value - 20) * 0.8, 0, 100) : null, weights.Dns,
            "100 at ≤20 ms, minus 0.8 points per additional ms");
        Add("Connectivity", internetUp, weights.Connectivity,
            "Percent of probes that confirmed Internet reachability");

        var normalized = ScoringWeights.Normalized(new ScoringWeights(
            WeightOf(components, "Latency"), WeightOf(components, "Packet loss"), WeightOf(components, "Jitter"),
            WeightOf(components, "Stability"), WeightOf(components, "DNS"), WeightOf(components, "Connectivity")));

        var final = new List<QualityComponentScore>();
        foreach (var c in components)
        {
            var w = c.Name switch
            {
                "Latency" => normalized.Latency, "Packet loss" => normalized.PacketLoss,
                "Jitter" => normalized.Jitter, "Stability" => normalized.Stability,
                "DNS" => normalized.Dns, _ => normalized.Connectivity
            };
            final.Add(c with { NormalizedWeight = w });
        }

        var totalWeight = final.Sum(c => c.NormalizedWeight);
        var score = totalWeight == 0 ? 50 : (int)Math.Round(final.Sum(c => c.Score * c.NormalizedWeight) / totalWeight);
        return (Math.Clamp(score, 0, 100), final);
    }

    private static double WeightOf(List<QualityComponentScore> components, string name) =>
        components.FirstOrDefault(c => c.Name == name)?.Weight ?? 0;
    private static double? BestPingAverage(IReadOnlyList<PingResult> pings) =>
        pings.Where(p => p.Statistics.AverageMs.HasValue && p.Statistics.Received > 0)
             .Select(p => p.Statistics.AverageMs).Cast<double?>().OrderBy(v => v).FirstOrDefault();
    private static double? BestPingLoss(IReadOnlyList<PingResult> pings) =>
        pings.Count == 0 ? null : pings.Min(p => p.Statistics.PacketLossPercent);
    private static double? BestPingJitter(IReadOnlyList<PingResult> pings) =>
        pings.Where(p => p.Statistics.JitterMs.HasValue).Select(p => p.Statistics.JitterMs).Cast<double?>().FirstOrDefault();
    private static double? FastestSuccessfulDns(IReadOnlyList<DnsAnswer> dns) =>
        dns.Where(d => d.Success).Select(d => (double?)d.ElapsedMs).OrderBy(v => v).FirstOrDefault();
    private static double? LastMonitorLatency(IReadOnlyList<MonitorSampleModel> samples) =>
        samples.Count == 0 ? null : samples[^1].InternetMs;
    private static double? LastMonitorLoss(IReadOnlyList<MonitorSampleModel> samples) =>
        samples.Count == 0 ? null : samples[^1].LossPercent;
    private static double? LastMonitorJitter(IReadOnlyList<MonitorSampleModel> samples) =>
        samples.Count == 0 ? null : samples[^1].JitterMs;
}
