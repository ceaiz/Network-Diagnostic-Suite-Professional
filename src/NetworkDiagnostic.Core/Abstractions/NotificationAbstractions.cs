using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Core.Abstractions;

/// <summary>Outcome of one notification attempt. <see cref="Success"/> is true only
/// when at least one channel was attempted and none failed. <see cref="Errors"/>
/// never contains credentials: Telegram failures are reported by HTTP status only
/// (the request URL embeds the bot token) and SMTP failures by a generic message.</summary>
public sealed record NotificationResult(
    bool Success,
    IReadOnlyList<string> ChannelsAttempted,
    IReadOnlyList<string> Errors)
{
    public static NotificationResult NoChannelsConfigured { get; } = new(
        false, [], ["No notification channel is enabled and configured."]);
}

/// <summary>Outbound alert notifications (Telegram bot + SMTP email).
/// Every method is fault-isolated by contract: a failed send is reported in the
/// returned <see cref="NotificationResult"/>, never thrown — the monitoring loop
/// must never die because a notification failed. Nothing in this service logs
/// credentials.</summary>
public interface INotificationService
{
    /// <summary>Sends one monitoring alert through every enabled, configured channel.
    /// Does nothing (and returns <see cref="NotificationResult.NoChannelsConfigured"/>)
    /// when notifications are disabled or no channel is usable. Never throws.</summary>
    Task<NotificationResult> SendAsync(NetworkEvent alert, CancellationToken ct = default);

    /// <summary>Sends a test message through every enabled, configured channel.
    /// When <paramref name="settingsOverride"/> is given it is used instead of the
    /// saved settings (the Settings page tests the values on screen, before saving).
    /// The master <c>Enabled</c> switch is ignored — a test is an explicit user
    /// action — but the per-channel switches still apply. Never throws.</summary>
    Task<NotificationResult> SendTestAsync(NotificationSettings? settingsOverride = null, CancellationToken ct = default);

    /// <summary>Fire-and-forget alert delivery for event handlers
    /// (<c>MonitoringEngine.AlertRaised</c>). Returns immediately and never throws;
    /// failures are swallowed by design (there is no caller to report them to).</summary>
    void Notify(NetworkEvent alert);

    /// <summary>Sends an arbitrary plain-text email through the configured SMTP
    /// channel only (v1.9.0, for the weekly report). The master switch is not
    /// consulted — the caller's own opt-in (the weekly-report setting) governs —
    /// but the SMTP channel must be enabled and configured. Never throws.</summary>
    Task<NotificationResult> SendEmailAsync(string subject, string body, CancellationToken ct = default);
}

/// <summary>Test seam for the SMTP transport: the production implementation wraps
/// <see cref="System.Net.Mail.SmtpClient"/>; tests substitute a fake that records
/// messages instead of touching the network. Kept deliberately narrow so the
/// service — not the caller — owns message formatting and validation.</summary>
public interface ISmtpSender
{
    Task SendAsync(
        string host, int port, bool useSsl, string? username, string? password,
        string from, string to, string subject, string body, CancellationToken ct);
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

    public static (string Subject, string Body) BuildTest() =>
        Build(new NetworkEvent(
            DateTimeOffset.Now, EventCategory.System, EventSeverity.Informational, "test",
            "This is a test notification from Network Diagnostic Suite Professional.",
            string.Empty));
}
