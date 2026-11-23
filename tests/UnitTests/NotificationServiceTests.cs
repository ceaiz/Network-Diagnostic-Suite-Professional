using System.Net;
using System.Net.Http;
using System.Net.Mail;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;
using Xunit;

namespace UnitTests;

/// <summary>Alert notifications (v1.7.0): message building, channel enablement,
/// fault isolation and the no-credentials-in-errors rule. No test touches the
/// network — the HTTP transport is a fake <see cref="HttpMessageHandler"/> and
/// SMTP is a fake <see cref="ISmtpSender"/>.</summary>
public sealed class NotificationServiceTests
{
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
        public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.OK;
        public string ResponseBody { get; set; } = """{"ok":true}""";
        public Exception? Throw { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            RequestBodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct));
            if (Throw is not null) throw Throw;
            return new HttpResponseMessage(StatusCode) { Content = new StringContent(ResponseBody) };
        }
    }

    private sealed record SmtpCall(string Host, int Port, bool UseSsl, string? Username, string? Password, string From, string To, string Subject, string Body);

    private sealed class FakeSmtpSender : ISmtpSender
    {
        public List<SmtpCall> Calls { get; } = [];
        public Exception? Throw { get; set; }

        public Task SendAsync(string host, int port, bool useSsl, string? username, string? password,
            string from, string recipient, string subject, string body, CancellationToken ct)
        {
            Calls.Add(new SmtpCall(host, port, useSsl, username, password, from, recipient, subject, body));
            if (Throw is not null) throw Throw;
            return Task.CompletedTask;
        }
    }

    private static NetworkEvent Alert(EventSeverity severity = EventSeverity.Critical) => new(
        new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero),
        EventCategory.Connectivity, severity, "internet",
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

    [Fact]
    public void DefaultsAreOffAndEmpty()
    {
        var n = new AppSettings().Notifications;
        Assert.False(n.Enabled);
        Assert.False(n.TelegramEnabled);
        Assert.False(n.SmtpEnabled);
        Assert.Equal(string.Empty, n.TelegramBotToken);
        Assert.Equal(string.Empty, n.TelegramChatId);
        Assert.Equal(string.Empty, n.SmtpHost);
        Assert.Equal(587, n.SmtpPort);
        Assert.True(n.SmtpUseSsl);
        Assert.Equal(string.Empty, n.SmtpPassword);
        Assert.False(n.HasUsableChannel);
    }

    [Fact]
    public async Task SendAsync_WhenDisabled_SendsNothing()
    {
        var http = new FakeHttpHandler();
        var smtp = new FakeSmtpSender();
        var service = Service(new AppSettings(), http, smtp);

        var result = await service.SendAsync(Alert());

        Assert.False(result.Success);
        Assert.Empty(result.ChannelsAttempted);
        Assert.Empty(http.Requests);
        Assert.Empty(smtp.Calls);
    }

    [Fact]
    public async Task SendAsync_TelegramEnabled_PostsToBotApi()
    {
        var http = new FakeHttpHandler();
        var service = Service(Settings(n =>
        {
            n.Enabled = true; n.TelegramEnabled = true;
            n.TelegramBotToken = "123456:TESTTOKEN"; n.TelegramChatId = "987654321";
        }), http);

        var result = await service.SendAsync(Alert());

        Assert.True(result.Success);
        Assert.Equal(["Telegram"], result.ChannelsAttempted);
        var request = Assert.Single(http.Requests);
        Assert.Equal("api.telegram.org", request.RequestUri!.Host);
        Assert.Contains("/sendMessage", request.RequestUri.AbsolutePath);
        Assert.Contains("987654321", Assert.Single(http.RequestBodies));
        Assert.Contains("Internet connectivity lost.", Assert.Single(http.RequestBodies));
    }

    [Fact]
    public async Task SendAsync_TelegramApiError_ReturnsFailureWithoutThrowing()
    {
        var http = new FakeHttpHandler { StatusCode = HttpStatusCode.InternalServerError, ResponseBody = """{"ok":false}""" };
        var service = Service(Settings(n =>
        {
            n.Enabled = true; n.TelegramEnabled = true;
            n.TelegramBotToken = "123456:SECRET-TOKEN"; n.TelegramChatId = "1";
        }), http);

        var result = await service.SendAsync(Alert());

        Assert.False(result.Success);
        Assert.Equal(["Telegram"], result.ChannelsAttempted);
        // The bot token must never leak into an error string (it is part of the URL).
        Assert.DoesNotContain("SECRET-TOKEN", string.Join(" ", result.Errors));
    }

    [Fact]
    public async Task SendAsync_TelegramTransportThrows_ReturnsFailureWithoutThrowing()
    {
        var http = new FakeHttpHandler { Throw = new HttpRequestException("boom https://api.telegram.org/bot123456:SECRET-TOKEN/sendMessage") };
        var service = Service(Settings(n =>
        {
            n.Enabled = true; n.TelegramEnabled = true;
            n.TelegramBotToken = "123456:SECRET-TOKEN"; n.TelegramChatId = "1";
        }), http);

        var result = await service.SendAsync(Alert());

        Assert.False(result.Success);
        Assert.DoesNotContain("SECRET-TOKEN", string.Join(" ", result.Errors));
    }

    [Fact]
    public async Task SendAsync_SmtpEnabled_CallsSmtpSender()
    {
        var smtp = new FakeSmtpSender();
        var service = Service(Settings(n =>
        {
            n.Enabled = true; n.SmtpEnabled = true;
            n.SmtpHost = "smtp.example.com"; n.SmtpPort = 587; n.SmtpUseSsl = true;
            n.SmtpUsername = "user"; n.SmtpPassword = "pw";
            n.SmtpFrom = "from@example.com"; n.SmtpTo = "to@example.com";
        }), smtp: smtp);

        var result = await service.SendAsync(Alert());

        Assert.True(result.Success);
        Assert.Equal(["Email"], result.ChannelsAttempted);
        var call = Assert.Single(smtp.Calls);
        Assert.Equal("smtp.example.com", call.Host);
        Assert.Equal(587, call.Port);
        Assert.Equal("from@example.com", call.From);
        Assert.Equal("to@example.com", call.To);
        Assert.Contains("Critical", call.Subject);
        Assert.Contains("Internet connectivity lost.", call.Body);
    }

    [Fact]
    public async Task SendAsync_SmtpSenderThrows_ReturnsFailureWithoutThrowing()
    {
        var smtp = new FakeSmtpSender { Throw = new SmtpException("relay denied for SECRET-PW") };
        var service = Service(Settings(n =>
        {
            n.Enabled = true; n.SmtpEnabled = true;
            n.SmtpHost = "smtp.example.com"; n.SmtpFrom = "a@b.c"; n.SmtpTo = "d@e.f";
            n.SmtpPassword = "SECRET-PW";
        }), smtp: smtp);

        var result = await service.SendAsync(Alert());

        Assert.False(result.Success);
        Assert.DoesNotContain("SECRET-PW", string.Join(" ", result.Errors));
    }

    [Fact]
    public async Task SendAsync_SmtpInvalidPort_SkipsChannel()
    {
        var smtp = new FakeSmtpSender();
        var service = Service(Settings(n =>
        {
            n.Enabled = true; n.SmtpEnabled = true; n.SmtpPort = 0;
            n.SmtpHost = "smtp.example.com"; n.SmtpFrom = "a@b.c"; n.SmtpTo = "d@e.f";
        }), smtp: smtp);

        var result = await service.SendAsync(Alert());

        Assert.False(result.Success);
        Assert.Empty(result.ChannelsAttempted);
        Assert.Empty(smtp.Calls);
    }

    [Fact]
    public async Task SendAsync_BothChannels_ReportsBoth()
    {
        var http = new FakeHttpHandler();
        var smtp = new FakeSmtpSender();
        var service = Service(Settings(n =>
        {
            n.Enabled = true;
            n.TelegramEnabled = true; n.TelegramBotToken = "t"; n.TelegramChatId = "1";
            n.SmtpEnabled = true; n.SmtpHost = "smtp.example.com"; n.SmtpFrom = "a@b.c"; n.SmtpTo = "d@e.f";
        }), http, smtp);

        var result = await service.SendAsync(Alert());

        Assert.True(result.Success);
        Assert.Equal(["Telegram", "Email"], result.ChannelsAttempted);
    }

    [Fact]
    public async Task Notify_DoesNotThrow_WhenTransportsFail()
    {
        var http = new FakeHttpHandler { Throw = new HttpRequestException("down") };
        var smtp = new FakeSmtpSender { Throw = new InvalidOperationException("down") };
        var service = Service(Settings(n =>
        {
            n.Enabled = true;
            n.TelegramEnabled = true; n.TelegramBotToken = "t"; n.TelegramChatId = "1";
            n.SmtpEnabled = true; n.SmtpHost = "smtp.example.com"; n.SmtpFrom = "a@b.c"; n.SmtpTo = "d@e.f";
        }), http, smtp);

        // Must return immediately and never throw, even with both transports failing.
        var exception = Record.Exception(() => service.Notify(Alert()));
        Assert.Null(exception);
        await Task.Delay(500);
        Assert.Single(http.Requests);
        Assert.Single(smtp.Calls);
    }

    [Fact]
    public void Build_IncludesSeverityMessageAndTimestamp()
    {
        var (subject, body) = NotificationMessage.Build(Alert(EventSeverity.Warning));

        Assert.Contains("Warning", subject);
        Assert.Contains("Connectivity", subject);
        Assert.Contains("Internet connectivity lost.", body);
        Assert.Contains("2026-11-10", body);
    }

    [Fact]
    public async Task SendTestAsync_UsesOverrideSettings_WhenSavedSettingsDisabled()
    {
        var http = new FakeHttpHandler();
        var service = Service(new AppSettings(), http);
        var onScreen = new NotificationSettings
        {
            Enabled = true, TelegramEnabled = true,
            TelegramBotToken = "123456:TESTTOKEN", TelegramChatId = "42"
        };

        var result = await service.SendTestAsync(onScreen);

        Assert.True(result.Success);
        Assert.Single(http.Requests);
        Assert.Contains("test notification", Assert.Single(http.RequestBodies), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendTestAsync_IgnoresMasterSwitch()
    {
        // A test is an explicit user action: per-channel switches apply, the
        // master switch does not.
        var http = new FakeHttpHandler();
        var service = Service(new AppSettings(), http);
        var onScreen = new NotificationSettings
        {
            Enabled = false, TelegramEnabled = true,
            TelegramBotToken = "t", TelegramChatId = "1"
        };

        var result = await service.SendTestAsync(onScreen);

        Assert.True(result.Success);
    }
}
