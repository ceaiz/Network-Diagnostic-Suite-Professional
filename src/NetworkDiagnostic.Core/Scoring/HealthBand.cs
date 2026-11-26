namespace NetworkDiagnostic.Core.Scoring;

/// <summary>
/// Plain-language band for a 0–100 network health score (v2.7.0, Phase 2 —
/// the global health bar in the shell). The score itself always comes from
/// <see cref="QualityScorer"/>; this type only names the band the score
/// falls in. Band mapping (also documented at the bar's code):
/// ≥ 85 Excellent · 70–84 Good · 50–69 Degraded · &lt; 50 Poor ·
/// no score at all (monitoring not running / no samples yet) = NoData,
/// which the UI shows honestly instead of a fabricated number.
/// </summary>
public enum HealthBand
{
    NoData = 0,
    Poor = 1,
    Degraded = 2,
    Good = 3,
    Excellent = 4
}

public static class HealthBandMapping
{
    /// <summary>Maps a quality score to its band; a null score (no data)
    /// maps to <see cref="HealthBand.NoData"/>. Out-of-range scores are
    /// clamped into 0–100 first.</summary>
    public static HealthBand ForScore(int? score)
    {
        if (score is null) return HealthBand.NoData;
        var value = Math.Clamp(score.Value, 0, 100);
        return value switch
        {
            >= 85 => HealthBand.Excellent,
            >= 70 => HealthBand.Good,
            >= 50 => HealthBand.Degraded,
            _ => HealthBand.Poor
        };
    }
}
