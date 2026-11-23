using System.Net;
using System.Net.Http;
using System.Text.Json;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;
using Xunit;

namespace UnitTests;

/// <summary>Generic webhook alert channel (v2.0.0): payload shaping per
/// <see cref="WebhookFormat"/>, channel enablement and URL validation, fault
/// isolation against the other channels, and the no-URL-in-errors rule (the
/// webhook URL embeds a token for Discord/Slack-style endpoints). No test
/// touches the network — the HTTP transport is a fake
/// <see cref="HttpMessageHandler"/> and SMTP is a fake <see cref="ISmtpSender"/>.</summary>
public sealed class WebhookNotificationTests
{
    private const string WebhookUrl = "https://hooks.example.com/SECRET-WEBHOOK-TOKEN";

    private sealed class FakeSettingsService : ISettingsService
    {
        public FakeSettingsService(AppSettings settings) => Current = settings;
        public AppSettings Current { get; set; }
        public string SettingsFilePath => string.Empty;
        public event EventHandler<AppSettings>? SettingsChanged;
        public AppSettings Load() => Current;
        public (bool Valid, string Error) Save(AppSettings settings)
        {
            Current = settings;
            SettingsChanged?.Invoke(this, settings);
            return (true, string.Empty);
        }
        public AppSettings Reset() => Current = new AppSettings();
    }

    private sealed class FakeHttpHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> RequestBodies { get; } = [];
        public Func<HttpRequestMessage, HttpStatusCode> StatusFor { get; set; } = _ => HttpStatusCode.OK;
        public string ResponseBody { get; set; } = """{"ok":true}""";
        public Exception? Throw { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            RequestBodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct));
            if (Throw is not null) throw Throw;
            return new HttpResponseMessage(StatusFor(request)) { Content = new StringContent(ResponseBody) };
        }
    }

    private sealed record SmtpCall(string Host, int Port, bool UseSsl, string? Username, string? Password, string From, string To, string Subject, string Body);

    private sealed class FakeSmtpSender : ISmtpSender
    {
        public List<SmtpCall> Calls { get; } = [];

        public Task SendAsync(string host, int port, bool useSsl, string? username, string? password,
            string from, string recipient, string subject, string body, CancellationToken ct)
        {
            Calls.Add(new SmtpCall(host, port, useSsl, username, password, from, recipient, subject, body));
            return Task.CompletedTask;
        }
    }

    private static readonly DateTimeOffset AlertTime = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    private static NetworkEvent Alert(EventSeverity severity = EventSeverity.Critical) => new(
        AlertTime, EventCategory.Connectivity, severity, "internet",
        "Internet connectivity lost.", "Internet connectivity lost.");

    private static AppSettings Settings(Action<NotificationSettings> configure)
    {
        var settings = new AppSettings();
        configure(settings.Notifications);
        return settings;
    }

    private static NotificationService Service(
        AppSettings settings, FakeHttpHandler? http = null, FakeSmtpSender? smtp = null) =>
        new(new FakeSettingsService(settings),
            http is null ? null : new HttpClient(http),
            smtp);

    private static void EnableWebhook(NotificationSettings n, WebhookFormat format = WebhookFormat.Generic)
    {
        n.WebhookEnabled = true;
        n.WebhookUrl = WebhookUrl;
        n.WebhookFormat = format;
    }

    private static void EnableTelegram(NotificationSettings n)
    {
        n.TelegramEnabled = true;
        n.TelegramBotToken = "123456:TESTTOKEN";
        n.TelegramChatId = "987654321";
    }

    // ---- Payload shaping (pure) ----

    [Fact]
    public void BuildWebhookPayload_Generic_HasTextTitleSeverityAndTimestamp()
    {
        var json = NotificationMessage.BuildWebhookPayload(
            WebhookFormat.Generic, "My title", "My body", "Critical", AlertTime);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("My body", root.GetProperty("text").GetString());
        Assert.Equal("My title", root.GetProperty("title").GetString());
        Assert.Equal("Critical", root.GetProperty("severity").GetString());
        var timestamp = root.GetProperty("timestamp").GetString();
        Assert.Equal(AlertTime, DateTimeOffset.Parse(timestamp!, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void BuildWebhookPayload_Discord_HasContentWithBoldTitle()
    {
        var json = NotificationMessage.BuildWebhookPayload(
            WebhookFormat.Discord, "My title", "My body", "Critical", AlertTime);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("**My title**\nMy body", doc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void BuildWebhookPayload_Slack_HasTextWithBoldTitle()
    {
        var json = NotificationMessage.BuildWebhookPayload(
            WebhookFormat.Slack, "My title", "My body", "Warning", AlertTime);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("*My title*\nMy body", doc.RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public void BuildWebhookPayload_Discord_TruncatesContentTo2000Chars()
    {
        var json = NotificationMessage.BuildWebhookPayload(
            WebhookFormat.Discord, "Alert", new string('x', 5000), "Critical", AlertTime);

        using var doc = JsonDocument.Parse(json);
        var content = doc.RootElement.GetProperty("content").GetString()!;
        Assert.Equal(2000, content.Length);
        Assert.StartsWith("**Alert**\n", content);
    }

    // ---- Channel behaviour ----

    [Fact]
    public async Task SendAsync_WebhookEnabled_PostsJsonPayload()
    {
        var http = new FakeHttpHandler();
        var service = Service(Settings(n =>
        {
            n.Enabled = true;
            EnableWebhook(n);
        }), http);

        var result = await service.SendAsync(Alert());

        Assert.True(result.Success);
        Assert.Equal(["Webhook"], result.ChannelsAttempted);
        var request = Assert.Single(http.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("hooks.example.com", request.RequestUri!.Host);
        Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
        using var doc = JsonDocument.Parse(Assert.Single(http.RequestBodies));
        Assert.Equal("Critical", doc.RootElement.GetProperty("severity").GetString());
        Assert.Contains("Critical alert", doc.RootElement.GetProperty("title").GetString());
        Assert.Contains("Internet connectivity lost.", doc.RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public async Task SendAsync_WebhookDisabled_NotAttempted()
    {
        var http = new FakeHttpHandler();
        var service = Service(Settings(n =>
        {
            n.Enabled = true;
            EnableTelegram(n);
            n.WebhookEnabled = false;
            n.WebhookUrl = WebhookUrl;
        }), http);

        var result = await service.SendAsync(Alert());

        Assert.True(result.Success);
        Assert.Equal(["Telegram"], result.ChannelsAttempted);
        var request = Assert.Single(http.Requests);
        Assert.Equal("api.telegram.org", request.RequestUri!.Host);
    }

    [Fact]
    public async Task SendAsync_WebhookInvalidUrl_NotAttempted()
    {
        var http = new FakeHttpHandler();
        var service = Service(Settings(n =>
        {
            n.Enabled = true;
            n.WebhookEnabled = true;
            n.WebhookUrl = "not a url";
        }), http);

        var result = await service.SendAsync(Alert());

        Assert.False(result.Success);
        Assert.Empty(result.ChannelsAttempted);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task SendAsync_WebhookNonHttpScheme_NotAttempted()
    {
        var http = new FakeHttpHandler();
        var service = Service(Settings(n =>
        {
            n.Enabled = true;
            n.WebhookEnabled = true;
            n.WebhookUrl = "ftp://hooks.example.com/alerts";
        }), http);

        var result = await service.SendAsync(Alert());

        Assert.False(result.Success);
        Assert.Empty(result.ChannelsAttempted);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task SendAsync_WebhookServerError_RecordsErrorButTelegramStillAttempted()
    {
        var http = new FakeHttpHandler
        {
            StatusFor = request => request.RequestUri!.Host == "hooks.example.com"
                ? HttpStatusCode.InternalServerError
                : HttpStatusCode.OK
        };
        var service = Service(Settings(n =>
        {
            n.Enabled = true;
            EnableTelegram(n);
            EnableWebhook(n);
        }), http);

        var result = await service.SendAsync(Alert());

        Assert.False(result.Success);
        Assert.Equal(["Telegram", "Webhook"], result.ChannelsAttempted);
        Assert.Equal(2, http.Requests.Count);
        Assert.Contains(http.Requests, r => r.RequestUri!.Host == "api.telegram.org");
        // The webhook URL is a credential and must never leak into an error string.
        Assert.DoesNotContain("SECRET-WEBHOOK-TOKEN", string.Join(" ", result.Errors));
        Assert.Contains(result.Errors, e => e.Contains("Webhook"));
    }

    [Fact]
    public async Task SendTestAsync_IncludesWebhook()
    {
        var http = new FakeHttpHandler();
        var service = Service(new AppSettings(), http);
        var onScreen = new NotificationSettings { Enabled = false };
        EnableWebhook(onScreen, WebhookFormat.Slack);

        var result = await service.SendTestAsync(onScreen);

        Assert.True(result.Success);
        Assert.Equal(["Webhook"], result.ChannelsAttempted);
        var request = Assert.Single(http.Requests);
        Assert.Equal("hooks.example.com", request.RequestUri!.Host);
        using var doc = JsonDocument.Parse(Assert.Single(http.RequestBodies));
        Assert.Contains("test notification", doc.RootElement.GetProperty("text").GetString(),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendEmailAsync_DoesNotCallWebhook()
    {
        var http = new FakeHttpHandler();
        var smtp = new FakeSmtpSender();
        var service = Service(Settings(n =>
        {
            n.Enabled = true;
            EnableWebhook(n);
            n.SmtpEnabled = true;
            n.SmtpHost = "smtp.example.com"; n.SmtpPort = 587;
            n.SmtpFrom = "from@example.com"; n.SmtpTo = "to@example.com";
        }), http, smtp);

        var result = await service.SendEmailAsync("Weekly report", "Report body.");

        Assert.True(result.Success);
        Assert.Equal(["Email"], result.ChannelsAttempted);
        Assert.Empty(http.Requests);
        Assert.Single(smtp.Calls);
    }
}
