namespace NetworkDiagnostic.Network;

/// <summary>A channel recommendation for one band (v1.9.0).</summary>
public sealed record ChannelAdvice(string Band, int Channel, double CongestionScore, string Reason);

/// <summary>
/// Wi-Fi best-channel recommendation (v1.9.0), pure over a survey list.
/// Candidate channels are the non-overlapping sets (1/6/11 on 2.4 GHz, a
/// spread of UNII channels on 5 GHz). A channel's congestion score sums,
/// over every observed network, its signal strength weighted by spectral
/// overlap: full weight on the same channel, partial within ±4 channels on
/// 2.4 GHz (channels are 5 MHz apart with ~20 MHz width), none beyond; on
/// 5 GHz only co-channel networks count. Lower is better.
/// </summary>
public static class WiFiChannelAdvisor
{
    private static readonly int[] Candidates24 = [1, 6, 11];
    private static readonly int[] Candidates5 = [36, 40, 44, 48, 52, 56, 60, 64, 100, 104, 108, 112, 116, 120, 124, 128, 132, 136, 140, 144, 149, 153, 157, 161, 165];

    public static IReadOnlyList<ChannelAdvice> Advise(IReadOnlyList<WiFiSurveyNetwork> networks)
    {
        var advice = new List<ChannelAdvice>();
        var on24 = networks.Where(n => n.Channel is not null && n.Band.Contains("2.4", StringComparison.OrdinalIgnoreCase)).ToList();
        var on5 = networks.Where(n => n.Channel is not null && !n.Band.Contains("2.4", StringComparison.OrdinalIgnoreCase)).ToList();
        if (on24.Count > 0) advice.Add(Best("2.4 GHz", on24, Candidates24, overlap24: true));
        if (on5.Count > 0) advice.Add(Best("5 GHz", on5, Candidates5, overlap24: false));
        return advice;
    }

    private static ChannelAdvice Best(string band, List<WiFiSurveyNetwork> networks, int[] candidates, bool overlap24)
    {
        var bestChannel = candidates[0];
        var bestScore = double.MaxValue;
        foreach (var candidate in candidates)
        {
            var score = 0.0;
            foreach (var network in networks)
            {
                var signal = Math.Clamp(network.SignalPercent ?? 25, 1, 100) / 100.0;
                var distance = Math.Abs(network.Channel!.Value - candidate);
                var weight = overlap24
                    ? distance switch { 0 => 1.0, 1 => 0.8, 2 => 0.6, 3 => 0.4, 4 => 0.2, _ => 0.0 }
                    : distance == 0 ? 1.0 : 0.0;
                score += signal * weight;
            }
            if (score < bestScore) { bestScore = score; bestChannel = candidate; }
        }
        var coChannel = networks.Count(n => n.Channel == bestChannel);
        var reason = coChannel == 0
            ? $"Channel {bestChannel} has no observed network on it in the {band} band."
            : $"Channel {bestChannel} is the least congested {band} channel ({coChannel} network(s) on it, weighted score {bestScore:F2}).";
        return new ChannelAdvice(band, bestChannel, Math.Round(bestScore, 2), reason);
    }
}
