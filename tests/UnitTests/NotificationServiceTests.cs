using System.Text.Json;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;
using Xunit;

namespace UnitTests;

/// <summary>Alert notifications: message building, gate behaviour, attempt
/// recording and fault isolation. Since v2.8.0 no outbound channel remains:
/// sends record an attempt and report that no channel is configured, and the
/// local alert surfaces (desktop/sound) are covered separately.</summary>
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

    private static NotificationService Service(AppSettings settings) =>
        new(new FakeSettingsService(settings));

    [Fact]
    public void DefaultsAreOff()
    {
        var n = new AppSettings().Notifications;
        Assert.False(n.Enabled);
        Assert.False(n.SoundOnAlert);
        Assert.True(n.DesktopNotificationsEnabled);
    }

    [Fact]
    public async Task SendAsync_WhenDisabled_ReturnsMasterSwitchOff()
    {
        var service = Service(new AppSettings());

        var result = await service.SendAsync(Alert());

        Assert.False(result.Success);
        Assert.Equal(NotificationResult.MasterSwitchOff, result);
        Assert.Empty(result.ChannelsAttempted);
    }

    [Fact]
    public async Task SendAsync_WhenEnabled_ReportsNoChannelsConfigured()
    {
        var service = Service(Settings(n => n.Enabled = true));

        var result = await service.SendAsync(Alert());

        Assert.False(result.Success);
        Assert.Equal(NotificationResult.NoChannelsConfigured, result);
        Assert.Empty(result.ChannelsAttempted);
    }

    [Fact]
    public async Task SendAsync_RecordsTheAttempt()
    {
        var service = Service(Settings(n => n.Enabled = true));
        NotificationAttempt? raised = null;
        service.AttemptCompleted += (_, a) => raised = a;

        var result = await service.SendAsync(Alert());

        Assert.NotNull(service.LastAttempt);
        Assert.False(service.LastAttempt!.IsTest);
        Assert.Equal(result, service.LastAttempt.Result);
        Assert.Equal(service.LastAttempt, raised);
        Assert.Contains("Critical alert", service.LastAttempt.Subject,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Notify_DoesNotThrow()
    {
        var service = Service(Settings(n => n.Enabled = true));

        // Must return immediately and never throw.
        var exception = Record.Exception(() => service.Notify(Alert()));
        Assert.Null(exception);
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
    public async Task SendTestAsync_UsesOverrideSettings_AndRecordsTestAttempt()
    {
        var service = Service(new AppSettings());
        var onScreen = new NotificationSettings { Enabled = true };

        var result = await service.SendTestAsync(onScreen);

        // No outbound channel remains, so even a well-formed test attempt
        // reports NoChannelsConfigured — but it IS recorded as a test.
        Assert.Equal(NotificationResult.NoChannelsConfigured, result);
        Assert.NotNull(service.LastAttempt);
        Assert.True(service.LastAttempt!.IsTest);
    }

    [Fact]
    public async Task SendTestAsync_IgnoresMasterSwitch()
    {
        // A test is an explicit user action: the master switch does not block
        // it, so the result is the no-channel result, not MasterSwitchOff.
        var service = Service(new AppSettings());
        var onScreen = new NotificationSettings { Enabled = false };

        var result = await service.SendTestAsync(onScreen);

        Assert.Equal(NotificationResult.NoChannelsConfigured, result);
        Assert.NotEqual(NotificationResult.MasterSwitchOff, result);
    }

    /// <summary>v2.8.0 outbound-channel removal: a settings file written by
    /// an older version carries fields for the removed channel (plus the
    /// sections removed in v2.6.0). Deserialization must not crash
    /// (System.Text.Json ignores unknown properties with
    /// <see cref="AppSettings.JsonOptions"/>), the surviving notification
    /// settings must be preserved, and re-serializing must not write the
    /// removed values back — so no saved setting can point at a removed
    /// channel. The removed field names appear ONLY in this legacy JSON
    /// fixture, as data, never as code references.</summary>
    [Fact]
    public void OldSettingsJson_WithRemovedSections_LoadsAndDropsRemovedChannel()
    {
        const string oldJson = """
        {
          "Notifications": {
            "Enabled": true,
            "SoundOnAlert": true,
            "LegacyChatEnabled": true,
            "LegacyChatToken": "old-token",
            "LegacyChatId": "42",
            "LegacyMailEnabled": true,
            "LegacyMailHost": "mail.example.com",
            "LegacyMailPassword": "old-password",
            "WebhookEnabled": true,
            "WebhookUrl": "https://hooks.example.com/removed",
            "WebhookFormat": "Generic"
          },
          "RemovedFeature": { "Enabled": true, "Folder": "removed" },
          "RemovedCommandsEnabled": true
        }
        """;

        var loaded = JsonSerializer.Deserialize<AppSettings>(oldJson, AppSettings.JsonOptions);

        Assert.NotNull(loaded);
        Assert.True(loaded.Notifications.Enabled);
        Assert.True(loaded.Notifications.SoundOnAlert);
        Assert.True(loaded.Notifications.DesktopNotificationsEnabled);

        var reserialized = JsonSerializer.Serialize(loaded, AppSettings.JsonOptions);
        Assert.DoesNotContain("LegacyChat", reserialized);
        Assert.DoesNotContain("LegacyMail", reserialized);
        Assert.DoesNotContain("RemovedFeature", reserialized);
        Assert.DoesNotContain("old-token", reserialized);
        Assert.DoesNotContain("old-password", reserialized);
        Assert.DoesNotContain("Webhook", reserialized);
        Assert.DoesNotContain("hooks.example.com", reserialized);
    }
}
