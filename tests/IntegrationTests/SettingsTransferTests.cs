using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Infrastructure.Settings;
using Xunit;

namespace IntegrationTests;

/// <summary>v1.9.0 password-protected settings export/import: round-trip,
/// wrong-password and tamper rejection, and rejection of non-export files.</summary>
public sealed class SettingsTransferTests
{
    private static AppSettings Sample() => new()
    {
        PingCount = 9,
        InternetProbeHost = "9.9.9.9",
        Notifications = new NotificationSettings
        {
            TelegramBotToken = "123:secret-token",
            SmtpPassword = "smtp-secret"
        }
    };

    [Fact]
    public void Round_trip_restores_settings_including_credentials()
    {
        var exported = SettingsTransfer.Export(Sample(), "correct horse");
        var imported = SettingsTransfer.Import(exported, "correct horse");
        Assert.Equal(9, imported.PingCount);
        Assert.Equal("9.9.9.9", imported.InternetProbeHost);
        Assert.Equal("123:secret-token", imported.Notifications.TelegramBotToken);
        Assert.Equal("smtp-secret", imported.Notifications.SmtpPassword);
    }

    [Fact]
    public void Export_does_not_contain_plaintext_credentials()
    {
        var exported = SettingsTransfer.Export(Sample(), "pw");
        Assert.DoesNotContain("secret-token", exported);
        Assert.DoesNotContain("smtp-secret", exported);
    }

    [Fact]
    public void Wrong_password_is_rejected()
    {
        var exported = SettingsTransfer.Export(Sample(), "right");
        Assert.Throws<InvalidDataException>(() => SettingsTransfer.Import(exported, "wrong"));
    }

    [Fact]
    public void Tampered_export_is_rejected()
    {
        var exported = SettingsTransfer.Export(Sample(), "pw");
        // Insert extra base64 characters at the start of the Data value
        // (located structurally, independent of the JSON indentation).
        var keyIndex = exported.IndexOf("\"Data\"", StringComparison.Ordinal);
        Assert.True(keyIndex >= 0);
        var colonIndex = exported.IndexOf(':', keyIndex);
        var valueQuote = exported.IndexOf('"', colonIndex);
        var tampered = exported.Insert(valueQuote + 1, "AAAA");
        Assert.NotEqual(exported, tampered);
        Assert.Throws<InvalidDataException>(() => SettingsTransfer.Import(tampered, "pw"));
    }

    [Fact]
    public void Non_export_file_is_rejected()
    {
        Assert.Throws<InvalidDataException>(() => SettingsTransfer.Import("{\"hello\":1}", "pw"));
        Assert.Throws<InvalidDataException>(() => SettingsTransfer.Import("not json", "pw"));
    }
}
