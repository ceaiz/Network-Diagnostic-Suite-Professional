using System.Globalization;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.6.0 (Phase 2/3 GUI wiring): tests for the pure logic behind the GUI
/// wiring — the history-answer renderer, the root-cause hint renderer, the
/// anomaly display unit and the desktop-notification/sound gate. The WPF
/// surfaces themselves cannot run in CI/sandbox; everything they render is
/// produced by these helpers from structured data + caller templates.
/// </summary>
public sealed class SmartBrainGuiWiringTests
{
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");

    private static HistoryAnswerTexts Texts() => new(
        NotUnderstood: "NOT_UNDERSTOOD",
        NoOutages: "No outages were recorded {0}.",
        OutageCount: "There were {0} outage(s) {1}.",
        OutageListHeader: "Outages {0}:",
        OutageLine: "{0} – {1} ({2})",
        OutageOngoing: "{0} – still ongoing",
        LongestOutage: "The longest outage {0} lasted {1}.",
        WorstLatency: "The worst latency {0} was {1:F1} ms at {2} ({3}).",
        NoLatencyData: "No latency measurements were recorded {0}.",
        WindowToday: "today", WindowYesterday: "yesterday", WindowThisWeek: "this week",
        DurationDaysHours: "{0} d {1} h", DurationHoursMinutes: "{0} h {1} min",
        DurationMinutesSeconds: "{0} min {1} s", DurationSeconds: "{0} s");

    private static HistoryAnswer Answer(HistoryIntent intent, IReadOnlyList<OutageInterval>? outages = null,
        int? count = null, TimeSpan? longest = null, LatencyExtreme? worst = null) => new(
        intent, HistoryWindowKind.Today,
        new DateTimeOffset(2026, 11, 26, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 11, 27, 0, 0, 0, TimeSpan.Zero),
        outages ?? [], count, longest, worst);

    [Fact]
    public void Render_NotUnderstood_ReturnsTheNotUnderstoodTemplate()
    {
        var text = HistoryAnswerRenderer.Render(Answer(HistoryIntent.NotUnderstood), Texts(), En);
        Assert.Equal("NOT_UNDERSTOOD", text);
    }

    [Fact]
    public void Render_OutageCount_FormatsCountAndWindow()
    {
        var text = HistoryAnswerRenderer.Render(
            Answer(HistoryIntent.OutageCount, count: 3), Texts(), En);
        Assert.Equal("There were 3 outage(s) today.", text);
    }

    [Fact]
    public void Render_OutageCountZero_FallsBackToNoOutages()
    {
        var text = HistoryAnswerRenderer.Render(
            Answer(HistoryIntent.OutageCount, count: 0), Texts(), En);
        Assert.Equal("No outages were recorded today.", text);
    }

    [Fact]
    public void Render_WhenDidOutagesHappen_ListsLocalTimesDurationsAndOngoing()
    {
        var start = new DateTimeOffset(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);
        var outages = new[]
        {
            new OutageInterval(start, start.AddMinutes(95)),
            new OutageInterval(start.AddHours(3), null)
        };
        var text = HistoryAnswerRenderer.Render(
            Answer(HistoryIntent.WhenDidOutagesHappen, outages, count: 2), Texts(), En);
        var lines = text.Split('\n', StringSplitOptions.TrimEntries);
        Assert.Equal(3, lines.Length);
        Assert.Equal("Outages today:", lines[0]);
        Assert.Contains("1 h 35 min", lines[1], StringComparison.Ordinal);
        Assert.Contains("still ongoing", lines[2], StringComparison.Ordinal);
        // Times are rendered in local time with the supplied culture.
        Assert.Contains(start.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", En), lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Render_LongestOutage_FormatsDuration_AndNoOutagesWhenNone()
    {
        var start = new DateTimeOffset(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);
        var outages = new[] { new OutageInterval(start, start.AddHours(2).AddMinutes(5)) };
        var text = HistoryAnswerRenderer.Render(
            Answer(HistoryIntent.LongestOutage, outages, count: 1, longest: TimeSpan.FromHours(2).Add(TimeSpan.FromMinutes(5))),
            Texts(), En);
        Assert.Equal("The longest outage today lasted 2 h 5 min.", text);
        Assert.Equal("No outages were recorded today.",
            HistoryAnswerRenderer.Render(Answer(HistoryIntent.LongestOutage), Texts(), En));
    }

    [Fact]
    public void Render_WorstLatency_FormatsValueTimeAndSource_AndNoDataFallback()
    {
        var at = new DateTimeOffset(2026, 11, 26, 9, 30, 0, TimeSpan.Zero);
        var text = HistoryAnswerRenderer.Render(
            Answer(HistoryIntent.WorstLatency, worst: new LatencyExtreme(812.34, at, "monitor_samples")),
            Texts(), En);
        Assert.Contains("812.3 ms", text, StringComparison.Ordinal);
        Assert.Contains("monitor_samples", text, StringComparison.Ordinal);
        Assert.Contains(at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", En), text, StringComparison.Ordinal);
        Assert.Equal("No latency measurements were recorded today.",
            HistoryAnswerRenderer.Render(Answer(HistoryIntent.WorstLatency), Texts(), En));
    }

    [Theory]
    [InlineData(0, 45, "45 s")]
    [InlineData(3, 7, "3 min 7 s")]
    [InlineData(65, 0, "1 h 5 min")]
    [InlineData(1500, 0, "1 d 1 h")]
    public void FormatDuration_PicksTheLargestTwoComponents(int minutes, int seconds, string expected)
    {
        var duration = TimeSpan.FromMinutes(minutes).Add(TimeSpan.FromSeconds(seconds));
        Assert.Equal(expected, HistoryAnswerRenderer.FormatDuration(duration, Texts(), En));
    }

    [Fact]
    public void FormatDuration_NegativeClampsToZero()
    {
        Assert.Equal("0 s", HistoryAnswerRenderer.FormatDuration(TimeSpan.FromSeconds(-5), Texts(), En));
    }

    // ── Root-cause hint rendering ──────────────────────────────────────────

    private static RootCauseHintTexts HintTexts() => new(
        Unknown: "UNKNOWN", IspOutage: "ISP", LocalGatewayProblem: "GATEWAY",
        DnsProblem: "DNS", TargetSpecific: "TARGET", WifiOrLanSuspect: "WIFI",
        ConfidenceSuffix: " (confidence {0:F0}%)");

    private static RootCauseSignals Signals() => new(null, null, null, null, null, null, null, false);

    [Theory]
    [InlineData(HintKind.IspOutage, "ISP")]
    [InlineData(HintKind.LocalGatewayProblem, "GATEWAY")]
    [InlineData(HintKind.DnsProblem, "DNS")]
    [InlineData(HintKind.TargetSpecific, "TARGET")]
    [InlineData(HintKind.WifiOrLanSuspect, "WIFI")]
    [InlineData(HintKind.Unknown, "UNKNOWN")]
    public void HintRenderer_SelectsTheTemplateForTheKind(HintKind kind, string expected)
    {
        var hint = new RootCauseHint(kind, 0, Signals());
        Assert.Equal(expected, RootCauseHintRenderer.Format(hint, HintTexts(), En));
    }

    [Fact]
    public void HintRenderer_AppendsConfidenceOnlyWhenPositive()
    {
        var hint = new RootCauseHint(HintKind.IspOutage, 90, Signals());
        Assert.Equal("ISP (confidence 90%)", RootCauseHintRenderer.Format(hint, HintTexts(), En));
    }

    // ── Desktop notification / sound gate ──────────────────────────────────

    [Fact]
    public void DesktopNotifications_DefaultOn_InSettings()
    {
        Assert.True(new NotificationSettings().DesktopNotificationsEnabled);
    }

    [Theory]
    [InlineData(EventSeverity.Warning, true)]
    [InlineData(EventSeverity.Critical, true)]
    [InlineData(EventSeverity.Informational, false)]
    [InlineData(EventSeverity.Healthy, false)]
    public void Gate_DesktopNotification_OnlyImportantSeverities(EventSeverity severity, bool expected)
    {
        var settings = new NotificationSettings { DesktopNotificationsEnabled = true };
        Assert.Equal(expected, DesktopNotificationGate.ShouldShowDesktopNotification(settings, severity));
    }

    [Fact]
    public void Gate_DesktopNotification_RespectsTheToggleAndNullSettings()
    {
        var off = new NotificationSettings { DesktopNotificationsEnabled = false };
        Assert.False(DesktopNotificationGate.ShouldShowDesktopNotification(off, EventSeverity.Critical));
        Assert.False(DesktopNotificationGate.ShouldShowDesktopNotification(null, EventSeverity.Critical));
    }

    [Fact]
    public void Gate_Sound_RequiresSoundOnAlertAndImportantSeverity()
    {
        var on = new NotificationSettings { SoundOnAlert = true };
        Assert.True(DesktopNotificationGate.ShouldPlaySound(on, EventSeverity.Warning));
        Assert.True(DesktopNotificationGate.ShouldPlaySound(on, EventSeverity.Critical));
        Assert.False(DesktopNotificationGate.ShouldPlaySound(on, EventSeverity.Informational));
        Assert.False(DesktopNotificationGate.ShouldPlaySound(new NotificationSettings(), EventSeverity.Critical));
        Assert.False(DesktopNotificationGate.ShouldPlaySound(null, EventSeverity.Critical));
    }

    [Theory]
    [InlineData(AnomalyKind.SustainedLatencyElevation, " ms")]
    [InlineData(AnomalyKind.JitterElevation, " ms")]
    [InlineData(AnomalyKind.DnsSlowdown, " ms")]
    [InlineData(AnomalyKind.LossBurst, "%")]
    [InlineData(AnomalyKind.ThroughputCollapse, " Mbps")]
    public void AnomalyPresentation_UnitMatchesTheEventFactory(AnomalyKind kind, string expected)
    {
        Assert.Equal(expected, AnomalyPresentation.Unit(kind));
    }
}
