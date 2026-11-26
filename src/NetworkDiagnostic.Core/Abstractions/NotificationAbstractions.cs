using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Core.Abstractions;

/// <summary>Outcome of one notification attempt. <see cref="Success"/> is true only
/// when at least one channel was attempted and none failed. <see cref="Errors"/>
/// never contains credentials.</summary>
public sealed record NotificationResult(
    bool Success,
    IReadOnlyList<string> ChannelsAttempted,
    IReadOnlyList<string> Errors)
{
    public static NotificationResult NoChannelsConfigured { get; } = new(
        false, [], ["No notification channel is enabled and configured."]);

    public static NotificationResult MasterSwitchOff { get; } = new(
        false, [], ["Blocked: the master notifications switch (Notifications.Enabled) is off."]);
}

/// <summary>Record of one notification attempt (v2.2.0), for observability.</summary>
public sealed record NotificationAttempt(DateTimeOffset TimeUtc, string Subject, NotificationResult Result, bool IsTest);

/// <summary>Alert notification dispatch. Since v2.8.0 the last outbound
/// channel was removed, so no implementation sends anything over the network:
/// the service records every attempt (including gate-blocked ones) for the
/// Diagnostics Log and the Settings page, and the local alert surfaces
/// (in-app alerts, desktop notifications, alert sound) are handled separately.
/// Every method is fault-isolated by contract: a failed attempt is reported in
/// the returned <see cref="NotificationResult"/>, never thrown — the monitoring
/// loop must never die because a notification failed.</summary>
public interface INotificationService
{
    /// <summary>Records one monitoring alert attempt. Returns
    /// <see cref="NotificationResult.MasterSwitchOff"/> when notifications are
    /// disabled and <see cref="NotificationResult.NoChannelsConfigured"/> when
    /// no channel is usable. Never throws.</summary>
    Task<NotificationResult> SendAsync(NetworkEvent alert, CancellationToken ct = default);

    /// <summary>Records a test attempt. When <paramref name="settingsOverride"/>
    /// is given it is used instead of the saved settings (the Settings page
    /// tests the values on screen, before saving). The master <c>Enabled</c>
    /// switch is ignored — a test is an explicit user action. Never throws.</summary>
    Task<NotificationResult> SendTestAsync(NotificationSettings? settingsOverride = null, CancellationToken ct = default);

    /// <summary>Fire-and-forget alert delivery for event handlers
    /// (<c>MonitoringEngine.AlertRaised</c>). Returns immediately and never throws;
    /// failures are swallowed by design (there is no caller to report them to).</summary>
    void Notify(NetworkEvent alert);

    /// <summary>Most recent attempt recorded by the service (v2.2.0), or null if none yet.</summary>
    NotificationAttempt? LastAttempt { get; }

    /// <summary>Raised after every SendAsync/SendTestAsync completion, including gate-blocked returns (v2.2.0).</summary>
    event EventHandler<NotificationAttempt>? AttemptCompleted;
}

/// <summary>Pure message formatting for alert notifications, shared by the service
/// and covered directly by tests (no I/O).</summary>
public static class NotificationMessage
{
    /// <summary>Concise subject + body for one alert: severity, category/target,
    /// message, evidence (when it adds anything) and local timestamp.</summary>
    public static (string Subject, string Body) Build(NetworkEvent alert)
    {
        var subject = $"[Network Diagnostic] {alert.Severity} alert — {alert.Category}";
        var body = $"Severity: {alert.Severity}\n" +
                   $"Category: {alert.Category} ({alert.Target})\n" +
                   $"Message: {alert.Message}\n" +
                   (string.IsNullOrWhiteSpace(alert.Evidence) || alert.Evidence == alert.Message
                       ? string.Empty
                       : $"Evidence: {alert.Evidence}\n") +
                   $"Time: {alert.Timestamp.LocalDateTime:yyyy-MM-dd HH:mm:ss}";
        return (subject, body);
    }

    public static (string Subject, string Body) BuildTest() => Build(BuildTestEvent());

    /// <summary>The synthetic event behind <see cref="BuildTest"/>.</summary>
    public static NetworkEvent BuildTestEvent() => new(
        DateTimeOffset.Now, EventCategory.System, EventSeverity.Informational, "test",
        "This is a test notification from Network Diagnostic Suite Professional.",
        string.Empty);
}
