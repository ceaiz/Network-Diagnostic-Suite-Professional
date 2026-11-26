using System.Net;
using System.Net.Http;
using System.Text.Json;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;
using Xunit;

namespace UnitTests;

/// <summary>Alert notifications: message building, channel enablement,
/// fault isolation and the no-credentials-in-errors rule. No test touches the
/// network — the HTTP transport is a fake <see cref="HttpMessageHandler"/>.
/// Since v2.6.0 the webhook is the only outbound channel.</summary>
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
        AppSettings settings, FakeHttpHandler? http = null) =>
        new(new FakeSettingsService(settings),
            http is null ? null : new HttpClient(http));

    private static void EnableWebhook(NotificationSettings n)
    {
        n.WebhookEnabled = true;
        n.WebhookUrl = "https://hooks.example.com/SECRET-WEBHOOK-TOKEN";
    }

    [Fact]
    public void DefaultsAreOffAndEmpty()
    {
        var n = new AppSettings().Notifications;
        Assert.False(n.Enabled);
        Assert.False(n.WebhookEnabled);
        Assert.Equal(string.Empty, n.WebhookUrl);
        Assert.False(n.HasUsableChannel);
    }

    [Fact]
    public async Task SendAsync_WhenDisabled_SendsNothing()
    {
        var http = new FakeHttpHandler();
        var service = Service(new AppSettings(), http);

        var result = await service.SendAsync(Alert());

        Assert.False(result.Success);
        Assert.Empty(result.ChannelsAttempted);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task SendAsync_WebhookEnabled_PostsPayload()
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
        Assert.Equal("hooks.example.com", request.RequestUri!.Host);
        Assert.Contains("Internet connectivity lost.", Assert.Single(http.RequestBodies));
    }

    [Fact]
    public async Task SendAsync_WebhookServerError_ReturnsFailureWithoutThrowingOrLeakingUrl()
    {
        var http = new FakeHttpHandler { StatusCode = HttpStatusCode.InternalServerError, ResponseBody = """{"ok":false}""" };
        var service = Service(Settings(n =>
        {
            n.Enabled = true;
            EnableWebhook(n);
        }), http);

        var result = await service.SendAsync(Alert());

        Assert.False(result.Success);
        Assert.Equal(["Webhook"], result.ChannelsAttempted);
        // The webhook URL embeds a token and must never leak into an error string.
        Assert.DoesNotContain("SECRET-WEBHOOK-TOKEN", string.Join(" ", result.Errors));
    }

    [Fact]
    public async Task SendAsync_WebhookTransportThrows_ReturnsFailureWithoutThrowingOrLeakingUrl()
    {
        var http = new FakeHttpHandler { Throw = new HttpRequestException("boom https://hooks.example.com/SECRET-WEBHOOK-TOKEN") };
        var service = Service(Settings(n =>
        {
            n.Enabled = true;
            EnableWebhook(n);
        }), http);

        var result = await service.SendAsync(Alert());

        Assert.False(result.Success);
        Assert.DoesNotContain("SECRET-WEBHOOK-TOKEN", string.Join(" ", result.Errors));
    }

    [Fact]
    public async Task Notify_DoesNotThrow_WhenTransportFails()
    {
        var http = new FakeHttpHandler { Throw = new HttpRequestException("down") };
        var service = Service(Settings(n =>
        {
            n.Enabled = true;
            EnableWebhook(n);
        }), http);

        // Must return immediately and never throw, even with the transport failing.
        var exception = Record.Exception(() => service.Notify(Alert()));
        Assert.Null(exception);
        await Task.Delay(500);
        Assert.Single(http.Requests);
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
        var onScreen = new NotificationSettings { Enabled = true };
        EnableWebhook(onScreen);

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
        var onScreen = new NotificationSettings { Enabled = false };
        EnableWebhook(onScreen);

        var result = await service.SendTestAsync(onScreen);

        Assert.True(result.Success);
    }

    /// <summary>v2.6.0 alert migration: a settings file written by an older
    /// version carries sections/fields for channels and features that no
    /// longer exist. Deserialization must not crash (System.Text.Json ignores
    /// unknown properties with <see cref="AppSettings.JsonOptions"/>), the
    /// surviving webhook channel must be preserved, and re-serializing must
    /// not write the removed values back — so no saved setting can point at
    /// a removed channel.</summary>
    [Fact]
    public void OldSettingsJson_WithRemovedSections_LoadsAndKeepsWebhook()
    {
        const string oldJson = """
        {
          "Notifications": {
            "Enabled": true,
            "LegacyChatEnabled": true,
            "LegacyChatToken": "old-token",
            "LegacyChatId": "42",
            "LegacyMailEnabled": true,
            "LegacyMailHost": "mail.example.com",
            "LegacyMailPassword": "old-password",
            "WebhookEnabled": true,
            "WebhookUrl": "https://hooks.example.com/kept",
            "WebhookFormat": "Generic"
          },
          "RemovedFeature": { "Enabled": true, "Folder": "removed" },
          "RemovedCommandsEnabled": true
        }
        """;

        var loaded = JsonSerializer.Deserialize<AppSettings>(oldJson, AppSettings.JsonOptions);

        Assert.NotNull(loaded);
        Assert.True(loaded.Notifications.Enabled);
        Assert.True(loaded.Notifications.WebhookEnabled);
        Assert.Equal("https://hooks.example.com/kept", loaded.Notifications.WebhookUrl);
        Assert.True(loaded.Notifications.HasUsableChannel);

        var reserialized = JsonSerializer.Serialize(loaded, AppSettings.JsonOptions);
        Assert.DoesNotContain("LegacyChat", reserialized);
        Assert.DoesNotContain("LegacyMail", reserialized);
        Assert.DoesNotContain("RemovedFeature", reserialized);
        Assert.DoesNotContain("old-token", reserialized);
        Assert.DoesNotContain("old-password", reserialized);
    }
}
