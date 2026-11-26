using System.Globalization;
using System.Text;

namespace NetworkDiagnostic.Analytics;

/// <summary>The intents <see cref="HistoryQuestionService"/> understands (v2.6.0, Phase 2).</summary>
public enum HistoryIntent
{
    /// <summary>The question matched no template. Answers are never fabricated for this intent.</summary>
    NotUnderstood,
    /// <summary>"When did the internet drop …?" — lists the outage intervals in the window.</summary>
    WhenDidOutagesHappen,
    /// <summary>"How many outages were there …?" — counts the outage intervals in the window.</summary>
    OutageCount,
    /// <summary>"How long was the longest outage …?" — duration of the longest interval in the window.</summary>
    LongestOutage,
    /// <summary>"What was the worst latency …?" — the maximum measured latency in the window.</summary>
    WorstLatency
}

/// <summary>The relative time window a question refers to.</summary>
public enum HistoryWindowKind { Today, Yesterday, ThisWeek }

/// <summary>One stored outage interval. <see cref="EndedAt"/> is null when the
/// outage was still ongoing at the end of the queried window (or monitoring stopped mid-outage).</summary>
public sealed record OutageInterval(DateTimeOffset StartedAt, DateTimeOffset? EndedAt)
{
    public TimeSpan? Duration => EndedAt is { } end ? end - StartedAt : null;
}

/// <summary>The worst (largest) latency measured in a window, and when it happened.</summary>
public sealed record LatencyExtreme(double ValueMs, DateTimeOffset At, string Source);

/// <summary>
/// Structured answer to a history question: the parsed intent, the resolved
/// window (absolute bounds, in the clock's offset), and the data computed from
/// stored history — outage intervals, their count, the longest duration and/or
/// the worst latency, whichever the intent asks for. The GUI renders prose
/// (FA/EN) from these fields; the service itself returns no prose.
/// <see cref="Understood"/> is false exactly for <see cref="HistoryIntent.NotUnderstood"/>.
/// </summary>
public sealed record HistoryAnswer(
    HistoryIntent Intent, HistoryWindowKind Window, DateTimeOffset From, DateTimeOffset To,
    IReadOnlyList<OutageInterval> Outages, int? OutageCount, TimeSpan? LongestOutage,
    LatencyExtreme? WorstLatency)
{
    public bool Understood => Intent != HistoryIntent.NotUnderstood;
}

/// <summary>
/// Read side of stored history for the Q&amp;A service. The Infrastructure
/// implementation derives outages from <c>monitor_samples</c> transitions
/// (internet_up flips) with a bounded transition query — it never streams a
/// whole window of raw samples — and the worst latency from aggregate
/// MAX queries over <c>monitor_samples</c>/<c>ping_results</c>.
/// </summary>
public interface IHistoryQuerySource
{
    Task<IReadOnlyList<OutageInterval>> GetOutagesAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);
    Task<LatencyExtreme?> GetWorstLatencyAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);
}

/// <summary>
/// Local, TEMPLATE-BASED history Q&amp;A (v2.6.0, Phase 2) — deliberately not
/// an LLM and no external calls: a question is matched against explicit
/// per-language templates (English + Persian), a relative window
/// (today / yesterday / this week) is resolved against an injectable clock,
/// and the answer is computed from real stored events/samples via
/// <see cref="IHistoryQuerySource"/>. Anything outside the templates returns
/// <see cref="HistoryIntent.NotUnderstood"/> instead of a guess.
///
/// Documented templates (matching is substring-based on normalized text —
/// Persian/Arabic digits are folded to Latin, Arabic ي/ك to ی/ک, text is
/// lower-cased and whitespace-collapsed):
///  EN: "when did the internet drop / go down / outage …", "how many outages / drops …",
///      "longest outage / drop / downtime …", "worst / highest latency / ping …"
///  FA: «کی قطع شد / چه زمانی قطع شد», «چند بار قطع شد / چند قطعی»,
///      «طولانی‌ترین قطعی / طولانی ترین قطعی», «بدترین پینگ / بیشترین پینگ / بدترین تأخیر»
///  Windows: "today" / «امروز», "yesterday" / «دیروز», "this week" / «این هفته»;
///  no window word defaults to Today. Weeks start on Monday (local time).
/// </summary>
public sealed class HistoryQuestionService
{
    private readonly IHistoryQuerySource _source;
    private readonly Func<DateTimeOffset> _clock;

    public HistoryQuestionService(IHistoryQuerySource source, Func<DateTimeOffset>? clock = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public async Task<HistoryAnswer> AskAsync(string? question, CancellationToken ct = default)
    {
        var now = _clock();
        var window = ResolveWindow(question, now, out var from, out var to);
        var intent = ParseIntent(question);
        if (intent == HistoryIntent.NotUnderstood)
            return new HistoryAnswer(intent, window, from, to, [], null, null, null);

        IReadOnlyList<OutageInterval> outages = [];
        int? outageCount = null;
        TimeSpan? longest = null;
        LatencyExtreme? worst = null;
        if (intent is HistoryIntent.WhenDidOutagesHappen or HistoryIntent.OutageCount or HistoryIntent.LongestOutage)
        {
            outages = await _source.GetOutagesAsync(from, to, ct).ConfigureAwait(false);
            outageCount = outages.Count;
            longest = outages.Where(o => o.Duration is not null)
                .Select(o => o.Duration!.Value).DefaultIfEmpty(TimeSpan.Zero).Max();
            if (intent == HistoryIntent.LongestOutage && outages.Count == 0) longest = null;
        }
        if (intent == HistoryIntent.WorstLatency)
            worst = await _source.GetWorstLatencyAsync(from, to, ct).ConfigureAwait(false);
        return new HistoryAnswer(intent, window, from, to, outages, outageCount, longest, worst);
    }

    /// <summary>Intent classification over normalized text. Order matters:
    /// "longest"/«طولانی‌ترین» and "worst"/«بدترین» are checked before the
    /// generic outage words they also contain.</summary>
    public static HistoryIntent ParseIntent(string? question)
    {
        if (string.IsNullOrWhiteSpace(question)) return HistoryIntent.NotUnderstood;
        var text = Normalize(question);
        if (ContainsAny(text, "longest", "طولانی ترین"))
            return HistoryIntent.LongestOutage;
        if (ContainsAny(text, "worst", "highest", "maximum", "بدترین", "بیشترین پینگ", "بیشترین تاخیر"))
            return HistoryIntent.WorstLatency;
        if (ContainsAny(text, "how many", "چند بار", "چند قطعی", "تعداد قطعی"))
            return HistoryIntent.OutageCount;
        if (ContainsAny(text, "when", "کی قطع", "چه زمانی", "قطع شد", "قطعی", "outage", "drop", "down", "disconnect"))
            return HistoryIntent.WhenDidOutagesHappen;
        return HistoryIntent.NotUnderstood;
    }

    /// <summary>Resolves the question's window word against <paramref name="now"/>
    /// (in now's own offset). No window word → Today.</summary>
    public static HistoryWindowKind ResolveWindow(string? question, DateTimeOffset now,
        out DateTimeOffset from, out DateTimeOffset to)
    {
        var text = question is null ? string.Empty : Normalize(question);
        var todayStart = new DateTimeOffset(now.Date, now.Offset);
        if (ContainsAny(text, "yesterday", "دیروز"))
        {
            from = todayStart.AddDays(-1);
            to = todayStart;
            return HistoryWindowKind.Yesterday;
        }
        if (ContainsAny(text, "this week", "این هفته"))
        {
            // Monday-start week: DayOfWeek Sunday=0..Saturday=6 → days since Monday.
            var sinceMonday = ((int)now.DayOfWeek + 6) % 7;
            from = todayStart.AddDays(-sinceMonday);
            to = from.AddDays(7);
            return HistoryWindowKind.ThisWeek;
        }
        from = todayStart;
        to = todayStart.AddDays(1);
        return HistoryWindowKind.Today;
    }

    /// <summary>
    /// Normalizes a question for template matching: folds Persian digits
    /// (۰-۹) and Arabic-Indic digits (٠-٩) to Latin, Arabic ي/ك to Persian
    /// ی/ک, ZWNJ to a space (so both «طولانی‌ترین» and «طولانی ترین» spellings
    /// match), lower-cases (invariant) and collapses whitespace.
    /// </summary>
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            var c = ch switch
            {
                >= '۰' and <= '۹' => (char)('0' + (ch - '۰')),
                >= '٠' and <= '٩' => (char)('0' + (ch - '٠')),
                'ي' => 'ی',
                'ك' => 'ک',
                'أ' or 'إ' or 'آ' => 'ا',
                '‌' => ' ', // ZWNJ
                _ => ch
            };
            sb.Append(c);
        }
        var lowered = sb.ToString().ToLower(CultureInfo.InvariantCulture);
        return string.Join(" ", lowered.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static bool ContainsAny(string text, params string[] needles)
    {
        foreach (var needle in needles)
            if (text.Contains(needle, StringComparison.Ordinal)) return true;
        return false;
    }
}
