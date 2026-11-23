using System.Globalization;
using System.Text.Json;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Core.Abstractions;

/// <summary>Outcome of one notification attempt. <see cref="Success"/> is true only
/// when at least one channel was attempted and none failed. <see cref="Errors"/>
/// never contains credentials: Telegram and webhook failures are reported by HTTP
/// status only (both request URLs embed a credential) and SMTP failures by a
/// generic message.</summary>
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

/// <summary>Outbound alert notifications (Telegram bot + generic webhook + SMTP email).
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

    /// <summary>Most recent attempt recorded by the service (v2.2.0), or null if none yet.</summary>
    NotificationAttempt? LastAttempt { get; }

    /// <summary>Raised after every SendAsync/SendTestAsync completion, including gate-blocked returns (v2.2.0).</summary>
    event EventHandler<NotificationAttempt>? AttemptCompleted;
}

/// <summary>Test seam for the SMTP transport: the production implementation wraps
/// <see cref="System.Net.Mail.SmtpClient"/>; tests substitute a fake that records
/// messages instead of touching the network. Kept deliberately narrow so the
/// service — not the caller — owns message formatting and validation.</summary>
public interface ISmtpSender
{
    Task SendAsync(
        string host, int port, bool useSsl, string? username, string? password,
        string from, string recipient, string subject, string body, CancellationToken ct);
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

    /// <summary>The synthetic event behind <see cref="BuildTest"/>, exposed so the
    /// service can reuse the test event's severity and timestamp (e.g. for the
    /// webhook payload) without forking the test message formatting.</summary>
    public static NetworkEvent BuildTestEvent() => new(
        DateTimeOffset.Now, EventCategory.System, EventSeverity.Informational, "test",
        "This is a test notification from Network Diagnostic Suite Professional.",
        string.Empty);

    /// <summary>Discord rejects message content longer than this many characters.</summary>
    private const int DiscordContentLimit = 2000;

    /// <summary>Shapes one alert as the JSON body for the generic webhook channel
    /// (v2.0.0). Pure: no I/O and no settings access, so tests cover it directly.
    /// <paramref name="title"/> and <paramref name="body"/> come from
    /// <see cref="Build"/> so every channel shows the same alert text;
    /// <paramref name="timestampUtc"/> is rendered ISO 8601 in UTC.</summary>
    public static string BuildWebhookPayload(
        WebhookFormat format, string title, string body, string severity, DateTimeOffset timestampUtc)
    {
        switch (format)
        {
            case WebhookFormat.Discord:
            {
                // Discord shape: a single "content" string. The body sits at the
                // end, so truncating the composed string truncates the body and
                // always keeps the title.
                var content = $"**{title}**\n{body}";
                if (content.Length > DiscordContentLimit)
                    content = content[..DiscordContentLimit];
                return JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    ["content"] = content
                });
            }
            case WebhookFormat.Slack:
                return JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    ["text"] = $"*{title}*\n{body}"
                });
            default: // WebhookFormat.Generic
                return JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    ["text"] = body,
                    ["title"] = title,
                    ["severity"] = severity,
                    ["timestamp"] = timestampUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)
                });
        }
    }
}
