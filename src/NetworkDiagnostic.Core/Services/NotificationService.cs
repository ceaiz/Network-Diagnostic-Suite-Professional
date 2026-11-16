using System.Net;
using System.Net.Http;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Core.Services;

/// <summary>Outbound alert notifications over Telegram (bot API), a generic
/// webhook (v2.0.0) and SMTP email.
/// Framework types only — <see cref="HttpClient"/> and <see cref="SmtpClient"/> —
/// so this lives in Core, where the existing unit-test project can cover it
/// (tests/UnitTests has no reference to Infrastructure). Settings are re-read
/// from <see cref="ISettingsService.Current"/> on every send, so saving new
/// settings in the UI takes effect without a restart.
///
/// Fault isolation: every channel send is wrapped in try/catch and every public
/// method returns a <see cref="NotificationResult"/> instead of throwing, so a
/// failing Telegram/webhook/SMTP call can never break the monitoring loop.
/// Credentials are never logged — this class has no logger at all — and Telegram
/// and webhook failures are reported by HTTP status only, because the bot token
/// and the webhook URL are part of the request URL and must never appear in an
/// error string or log line.
/// </summary>
public sealed class NotificationService : INotificationService, IDisposable
{
    private const string TelegramApiBase = "https://api.telegram.org/bot";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly ISettingsService _settings;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly ISmtpSender _smtp;

    /// <param name="settings">Settings source; re-read on every send.</param>
    /// <param name="http">Injected for tests (pass an <see cref="HttpClient"/> built
    /// over a fake <see cref="HttpMessageHandler"/>). When null the service creates
    /// and owns its own client.</param>
    /// <param name="smtpSender">Injected for tests; defaults to the real
    /// <see cref="SmtpClient"/> wrapper.</param>
    public NotificationService(ISettingsService settings, HttpClient? http = null, ISmtpSender? smtpSender = null)
    {
        _settings = settings;
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = Timeout };
        _smtp = smtpSender ?? new SmtpMailSender();
    }

    public void Notify(NetworkEvent alert)
    {
        try
        {
            // Fire-and-forget: SendAsync never throws (it reports failures in its
            // result), and the extra guard covers the settings read itself.
            _ = SendAsync(alert);
        }
        catch
        {
            // A notification must never surface an exception to an event raiser.
        }
    }

    public Task<NotificationResult> SendAsync(NetworkEvent alert, CancellationToken ct = default)
    {
        var (subject, body) = NotificationMessage.Build(alert);
        return SendCoreAsync(CurrentSettings(), requireMasterSwitch: true,
            subject, body, alert.Severity.ToString(), alert.Timestamp, ct);
    }

    public Task<NotificationResult> SendTestAsync(NotificationSettings? settingsOverride = null, CancellationToken ct = default)
    {
        var testEvent = NotificationMessage.BuildTestEvent();
        var (subject, body) = NotificationMessage.Build(testEvent);
        // A test is an explicit user action, so it ignores the master switch but
        // still honours the per-channel switches (see NotificationSettings).
        return SendCoreAsync(settingsOverride ?? CurrentSettings(), requireMasterSwitch: false,
            subject, body, testEvent.Severity.ToString(), testEvent.Timestamp, ct);
    }

    public Task<NotificationResult> SendEmailAsync(string subject, string body, CancellationToken ct = default)
    {
        // Email only: a copy of the current settings with the Telegram and
        // webhook channels switched off, so the report never lands in the
        // alert chat or on the alert webhook.
        var current = CurrentSettings();
        var emailOnly = new NotificationSettings
        {
            Enabled = current.Enabled,
            SoundOnAlert = current.SoundOnAlert,
            TelegramEnabled = false,
            WebhookEnabled = false,
            SmtpEnabled = current.SmtpEnabled,
            SmtpHost = current.SmtpHost,
            SmtpPort = current.SmtpPort,
            SmtpUseSsl = current.SmtpUseSsl,
            SmtpUsername = current.SmtpUsername,
            SmtpPassword = current.SmtpPassword,
            SmtpFrom = current.SmtpFrom,
            SmtpTo = current.SmtpTo
        };
        // Severity/timestamp only feed the webhook payload, which is disabled
        // in this copy, so inert values are passed.
        return SendCoreAsync(emailOnly, requireMasterSwitch: false,
            subject, body, string.Empty, DateTimeOffset.UtcNow, ct);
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
                return NotificationResult.NoChannelsConfigured;
            if (!settings.HasUsableChannel)
                return NotificationResult.NoChannelsConfigured;

            if (settings.TelegramEnabled
                && !string.IsNullOrWhiteSpace(settings.TelegramBotToken)
                && !string.IsNullOrWhiteSpace(settings.TelegramChatId))
            {
                attempted.Add("Telegram");
                try
                {
                    await SendTelegramAsync(settings.TelegramBotToken.Trim(), settings.TelegramChatId.Trim(), body, ct);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
                {
                    // Never include the exception message: HttpClient errors can embed
                    // the request URI, which contains the bot token.
                    errors.Add("Telegram send failed (network or API error).");
                }
                catch (Exception)
                {
                    errors.Add("Telegram send failed.");
                }
            }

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

            if (settings.SmtpEnabled
                && !string.IsNullOrWhiteSpace(settings.SmtpHost)
                && settings.SmtpPort is >= 1 and <= 65535
                && !string.IsNullOrWhiteSpace(settings.SmtpFrom)
                && !string.IsNullOrWhiteSpace(settings.SmtpTo))
            {
                attempted.Add("Email");
                try
                {
                    await _smtp.SendAsync(
                        settings.SmtpHost.Trim(), settings.SmtpPort, settings.SmtpUseSsl,
                        string.IsNullOrWhiteSpace(settings.SmtpUsername) ? null : settings.SmtpUsername.Trim(),
                        settings.SmtpPassword, // passed through, never logged
                        settings.SmtpFrom.Trim(), settings.SmtpTo.Trim(), subject, body, ct);
                }
                catch (Exception)
                {
                    // SmtpException messages can contain server text; keep it generic.
                    errors.Add("Email send failed.");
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

    private async Task SendTelegramAsync(string botToken, string chatId, string text, CancellationToken ct)
    {
        // The bot token is part of the URL by Telegram API design; it is never
        // written to any log, error string or exception message by this class.
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TelegramApiBase}{botToken}/sendMessage");
        var payload = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["chat_id"] = chatId,
            ["text"] = text
        });
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, ct);
        var responseBody = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode || (responseBody.Length > 0 && !responseBody.Contains("\"ok\":true", StringComparison.Ordinal)))
            throw new HttpRequestException($"Telegram API returned HTTP {(int)response.StatusCode}.");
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

/// <summary>Production <see cref="ISmtpSender"/>: a thin wrapper over
/// <see cref="SmtpClient"/> so the service stays testable without real mail.</summary>
public sealed class SmtpMailSender : ISmtpSender
{
    public async Task SendAsync(
        string host, int port, bool useSsl, string? username, string? password,
        string from, string to, string subject, string body, CancellationToken ct)
    {
        using var client = new SmtpClient(host, port)
        {
            EnableSsl = useSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Timeout = (int)TimeSpan.FromSeconds(10).TotalMilliseconds
        };
        if (!string.IsNullOrWhiteSpace(username))
            client.Credentials = new NetworkCredential(username, password ?? string.Empty);
        using var message = new MailMessage(from, to, subject, body);
        await client.SendMailAsync(message, ct);
    }
}
