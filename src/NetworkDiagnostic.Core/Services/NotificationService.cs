using System.Net.Http;
using System.Text;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Core.Services;

/// <summary>Outbound alert notifications over a generic webhook (v2.0.0).
/// Framework types only — <see cref="HttpClient"/> — so this lives in Core,
/// where the existing unit-test project can cover it (tests/UnitTests has no
/// reference to Infrastructure). Settings are re-read from
/// <see cref="ISettingsService.Current"/> on every send, so saving new
/// settings in the UI takes effect without a restart.
///
/// Fault isolation: every channel send is wrapped in try/catch and every public
/// method returns a <see cref="NotificationResult"/> instead of throwing, so a
/// failing webhook call can never break the monitoring loop.
/// Credentials are never logged — this class has no logger at all — and webhook
/// failures are reported by HTTP status only, because the webhook URL is part
/// of the request URL and must never appear in an error string or log line.
///
/// v2.6.0: two former outbound channels were removed; the webhook is the
/// only outbound channel left (in-app alerts and the alert sound are separate
/// and unaffected).
/// </summary>
public sealed class NotificationService : INotificationService, IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly ISettingsService _settings;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly AppDiagnosticsLog? _diagnostics;
    private NotificationAttempt? _lastAttempt;

    public NotificationAttempt? LastAttempt => _lastAttempt;
    public event EventHandler<NotificationAttempt>? AttemptCompleted;

    private NotificationAttempt RecordAttempt(string subject, NotificationResult result, bool isTest)
    {
        var attempt = new NotificationAttempt(DateTimeOffset.UtcNow, subject, result, isTest);
        _lastAttempt = attempt;
        try
        {
            _diagnostics?.Add(DiagnosticsCategories.Notifications,
                result.Success
                    ? $"Notification sent ({(isTest ? "test" : "real")}): {subject} via {string.Join(", ", result.ChannelsAttempted)}"
                    : $"Notification not sent ({(isTest ? "test" : "real")}): {subject} — {(result.Errors.Count > 0 ? result.Errors[0] : "no channels attempted")}");
        }
        catch { /* diagnostics must never break sending */ }
        try { AttemptCompleted?.Invoke(this, attempt); } catch { }
        return attempt;
    }

    /// <summary>Pure gate evaluation for a REAL alert: returns blocking reasons
    /// (master off; no usable channel; per-channel enabled-but-incomplete).
    /// Empty list means a real alert would be attempted.</summary>
    public static IReadOnlyList<string> EvaluateRealAlertGates(NotificationSettings settings)
    {
        var reasons = new List<string>();
        if (settings is null)
        {
            reasons.Add("Notification settings are unavailable.");
            return reasons;
        }
        if (!settings.Enabled)
            reasons.Add("Blocked: the master notifications switch (Notifications.Enabled) is off.");
        if (settings.WebhookEnabled && !(Uri.TryCreate(settings.WebhookUrl, UriKind.Absolute, out var wh) && (wh.Scheme == Uri.UriSchemeHttps || wh.Scheme == Uri.UriSchemeHttp)))
            reasons.Add("Webhook is enabled but its URL is missing or invalid.");
        if (!settings.HasUsableChannel)
            reasons.Add("No notification channel is enabled and configured.");
        return reasons;
    }

    /// <param name="settings">Settings source; re-read on every send.</param>
    /// <param name="http">Injected for tests (pass an <see cref="HttpClient"/> built
    /// over a fake <see cref="HttpMessageHandler"/>). When null the service creates
    /// and owns its own client.</param>
    public NotificationService(ISettingsService settings, HttpClient? http = null, AppDiagnosticsLog? diagnostics = null)
    {
        _settings = settings;
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = Timeout };
        _diagnostics = diagnostics;
    }

    public void Notify(NetworkEvent alert)
    {
        // Fire-and-forget: SendAsync reports channel failures in its result
        // (recorded by RecordAttempt), and the wrapper records anything that
        // escapes it (e.g. message construction) instead of letting it fault
        // the discarded task unobserved (v2.3.0, Task 3).
        _ = NotifySafeAsync(alert);
    }

    private async Task NotifySafeAsync(NetworkEvent alert)
    {
        try
        {
            await SendAsync(alert);
        }
        catch (Exception ex)
        {
            // A notification must never surface an exception to an event raiser.
            // Type name only: send-path exception text can embed request URIs
            // (the webhook URL), which are never logged by this class.
            try
            {
                _diagnostics?.Add(DiagnosticsCategories.Notifications,
                    $"Notification dispatch failed: {ex.GetType().Name}.");
            }
            catch { /* diagnostics must never break sending */ }
        }
    }

    public async Task<NotificationResult> SendAsync(NetworkEvent alert, CancellationToken ct = default)
    {
        var (subject, body) = NotificationMessage.Build(alert);
        var result = await SendCoreAsync(CurrentSettings(), requireMasterSwitch: true,
            subject, body, alert.Severity.ToString(), alert.Timestamp, ct);
        RecordAttempt(subject, result, isTest: false);
        return result;
    }

    public async Task<NotificationResult> SendTestAsync(NotificationSettings? settingsOverride = null, CancellationToken ct = default)
    {
        var testEvent = NotificationMessage.BuildTestEvent();
        var (subject, body) = NotificationMessage.Build(testEvent);
        // A test is an explicit user action, so it ignores the master switch but
        // still honours the per-channel switches (see NotificationSettings).
        var result = await SendCoreAsync(settingsOverride ?? CurrentSettings(), requireMasterSwitch: false,
            subject, body, testEvent.Severity.ToString(), testEvent.Timestamp, ct);
        RecordAttempt(subject, result, isTest: true);
        return result;
    }

    private NotificationSettings CurrentSettings()
    {
        try
        {
            // A pre-v1.7.0 settings file (or an explicit null) yields null here.
            return _settings.Current.Notifications ?? new NotificationSettings();
        }
        catch
        {
            // Unreadable settings must degrade to "send nothing", never throw.
            return new NotificationSettings();
        }
    }

    private async Task<NotificationResult> SendCoreAsync(
        NotificationSettings settings, bool requireMasterSwitch, string subject, string body,
        string severity, DateTimeOffset timestampUtc, CancellationToken ct)
    {
        var attempted = new List<string>();
        var errors = new List<string>();
        try
        {
            if (requireMasterSwitch && !settings.Enabled)
                return NotificationResult.MasterSwitchOff;
            if (!settings.HasUsableChannel)
                return NotificationResult.NoChannelsConfigured;

            if (settings.WebhookEnabled
                && Uri.TryCreate(settings.WebhookUrl?.Trim(), UriKind.Absolute, out var webhookUri)
                && (webhookUri.Scheme == Uri.UriSchemeHttp || webhookUri.Scheme == Uri.UriSchemeHttps))
            {
                attempted.Add("Webhook");
                try
                {
                    await SendWebhookAsync(webhookUri, settings.WebhookFormat, subject, body, severity, timestampUtc, ct);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
                {
                    // Never include the exception message: HttpClient errors can embed
                    // the request URI, and the webhook URL is itself a credential.
                    errors.Add("Webhook send failed (network or API error).");
                }
                catch (Exception)
                {
                    errors.Add("Webhook send failed.");
                }
            }
        }
        catch (Exception)
        {
            // Last-resort guard for the (already guarded) settings read / list work.
            errors.Add("Notification send failed.");
        }

        return new NotificationResult(
            attempted.Count > 0 && errors.Count == 0, attempted, errors);
    }

    private async Task SendWebhookAsync(
        Uri url, WebhookFormat format, string title, string body, string severity, DateTimeOffset timestampUtc, CancellationToken ct)
    {
        // The webhook URL is a credential for Discord/Slack-style endpoints (it
        // embeds a token); it is never written to any log, error string or
        // exception message by this class — failures are reported by status only.
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        var payload = NotificationMessage.BuildWebhookPayload(format, title, body, severity, timestampUtc);
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Webhook returned HTTP {(int)response.StatusCode}.");
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
