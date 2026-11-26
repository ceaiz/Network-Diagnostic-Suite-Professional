using System.Globalization;
using System.Text;

namespace NetworkDiagnostic.Analytics;

/// <summary>Display unit for an anomaly kind (v2.6.0, Phase 2 GUI wiring):
/// mirrors <see cref="AnomalyEventFactory"/>'s unit choice so the Live
/// Monitoring grid and the recorded events agree.</summary>
public static class AnomalyPresentation
{
    public static string Unit(AnomalyKind kind) => kind switch
    {
        AnomalyKind.LossBurst => "%",
        AnomalyKind.ThroughputCollapse => " Mbps",
        _ => " ms"
    };
}

/// <summary>Localized templates for a root-cause hint (v2.6.0, Phase 2 GUI
/// wiring). The GUI fills these from its string dictionaries; Analytics only
/// selects and formats, so the selection logic is unit-testable without WPF.</summary>
public sealed record RootCauseHintTexts(
    string Unknown, string IspOutage, string LocalGatewayProblem, string DnsProblem,
    string TargetSpecific, string WifiOrLanSuspect, string ConfidenceSuffix);

/// <summary>Renders a <see cref="RootCauseHint"/> as one line of prose from
/// caller-supplied localized templates: the kind picks the template, and a
/// positive confidence appends the formatted confidence suffix.</summary>
public static class RootCauseHintRenderer
{
    public static string TemplateFor(HintKind kind, RootCauseHintTexts texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        return kind switch
        {
            HintKind.IspOutage => texts.IspOutage,
            HintKind.LocalGatewayProblem => texts.LocalGatewayProblem,
            HintKind.DnsProblem => texts.DnsProblem,
            HintKind.TargetSpecific => texts.TargetSpecific,
            HintKind.WifiOrLanSuspect => texts.WifiOrLanSuspect,
            _ => texts.Unknown
        };
    }

    public static string Format(RootCauseHint hint, RootCauseHintTexts texts, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(hint);
        ArgumentNullException.ThrowIfNull(texts);
        ArgumentNullException.ThrowIfNull(culture);
        var prose = TemplateFor(hint.Kind, texts);
        if (hint.ConfidencePercent > 0 && !string.IsNullOrEmpty(texts.ConfidenceSuffix))
        {
            try { prose += string.Format(culture, texts.ConfidenceSuffix, hint.ConfidencePercent); }
            catch (FormatException) { /* a bad template must not hide the hint itself */ }
        }
        return prose;
    }
}

/// <summary>Localized templates for a history Q&amp;A answer (v2.6.0, Phase 2
/// GUI wiring). Placeholder contract (identical in every language):
/// NoOutages {0}=window; OutageCount {0}=count {1}=window; OutageListHeader
/// {0}=window; OutageLine {0}=start {1}=end {2}=duration; OutageOngoing
/// {0}=start; LongestOutage {0}=window {1}=duration; WorstLatency {0}=window
/// {1}=value ms {2}=local time {3}=source; NoLatencyData {0}=window;
/// duration templates take whole day/hour/minute/second components.</summary>
public sealed record HistoryAnswerTexts(
    string NotUnderstood, string NoOutages, string OutageCount, string OutageListHeader,
    string OutageLine, string OutageOngoing, string LongestOutage, string WorstLatency,
    string NoLatencyData, string WindowToday, string WindowYesterday, string WindowThisWeek,
    string DurationDaysHours, string DurationHoursMinutes, string DurationMinutesSeconds,
    string DurationSeconds);

/// <summary>Renders a structured <see cref="HistoryAnswer"/> as localized
/// prose. Pure (templates + culture in, text out) so the GUI stays a thin
/// dictionary lookup and the rendering is unit-testable without WPF. All
/// numbers/times are formatted with the supplied culture; times are local.</summary>
public static class HistoryAnswerRenderer
{
    public static string WindowLabel(HistoryAnswer answer, HistoryAnswerTexts texts)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(texts);
        return answer.Window switch
        {
            HistoryWindowKind.Yesterday => texts.WindowYesterday,
            HistoryWindowKind.ThisWeek => texts.WindowThisWeek,
            _ => texts.WindowToday
        };
    }

    public static string FormatDuration(TimeSpan duration, HistoryAnswerTexts texts, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(texts);
        ArgumentNullException.ThrowIfNull(culture);
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        if (duration.TotalDays >= 1)
            return string.Format(culture, texts.DurationDaysHours, (int)duration.TotalDays, duration.Hours);
        if (duration.TotalHours >= 1)
            return string.Format(culture, texts.DurationHoursMinutes, (int)duration.TotalHours, duration.Minutes);
        if (duration.TotalMinutes >= 1)
            return string.Format(culture, texts.DurationMinutesSeconds, (int)duration.TotalMinutes, duration.Seconds);
        return string.Format(culture, texts.DurationSeconds, (int)duration.TotalSeconds);
    }

    public static string Render(HistoryAnswer answer, HistoryAnswerTexts texts, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(texts);
        ArgumentNullException.ThrowIfNull(culture);
        if (!answer.Understood) return texts.NotUnderstood;
        var window = WindowLabel(answer, texts);
        switch (answer.Intent)
        {
            case HistoryIntent.OutageCount:
                return answer.OutageCount is > 0
                    ? string.Format(culture, texts.OutageCount, answer.OutageCount.Value, window)
                    : string.Format(culture, texts.NoOutages, window);
            case HistoryIntent.WhenDidOutagesHappen:
            {
                if (answer.Outages.Count == 0)
                    return string.Format(culture, texts.NoOutages, window);
                var sb = new StringBuilder(string.Format(culture, texts.OutageListHeader, window));
                foreach (var outage in answer.Outages)
                {
                    sb.AppendLine();
                    var start = outage.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", culture);
                    sb.Append(outage.EndedAt is { } end && outage.Duration is { } duration
                        ? string.Format(culture, texts.OutageLine, start,
                            end.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", culture),
                            FormatDuration(duration, texts, culture))
                        : string.Format(culture, texts.OutageOngoing, start));
                }
                return sb.ToString();
            }
            case HistoryIntent.LongestOutage:
                return answer.LongestOutage is { } longest && answer.Outages.Count > 0
                    ? string.Format(culture, texts.LongestOutage, window, FormatDuration(longest, texts, culture))
                    : string.Format(culture, texts.NoOutages, window);
            case HistoryIntent.WorstLatency:
                return answer.WorstLatency is { } worst
                    ? string.Format(culture, texts.WorstLatency, window, worst.ValueMs,
                        worst.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", culture), worst.Source)
                    : string.Format(culture, texts.NoLatencyData, window);
            default:
                return texts.NotUnderstood;
        }
    }
}
