using System.Text.Json;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Infrastructure.Settings;
using Xunit;

namespace IntegrationTests;

/// <summary>v1.8.0: notification credentials are DPAPI-protected at rest in
/// settings.json, legacy plain-text files migrate on load, and nothing about
/// the in-memory model changes. DPAPI itself is Windows-only; on other
/// platforms protection is a documented pass-through, so the disk assertions
/// are conditional and the round-trip assertions run everywhere.</summary>
public sealed class SecretProtectionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-secrets-" + Guid.NewGuid().ToString("N"));

    public SecretProtectionTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void Protect_Unprotect_RoundTrips()
    {
        const string secret = "123456:telegram-bot-token";
        var stored = SecretProtection.Protect(secret);
        if (SecretProtection.IsSupported)
        {
            Assert.True(SecretProtection.IsProtected(stored));
            Assert.DoesNotContain(secret, stored);
        }
        Assert.Equal(secret, SecretProtection.Unprotect(stored));
        Assert.Equal(string.Empty, SecretProtection.Protect(string.Empty));
        Assert.Equal(string.Empty, SecretProtection.Unprotect(string.Empty));
    }

    [Fact]
    public void Unprotect_OfUndecryptableValue_ReturnsEmpty_NotThrow()
    {
        if (!SecretProtection.IsSupported) return; // pass-through platforms store no protected values
        Assert.Equal(string.Empty, SecretProtection.Unprotect("dpapi:not!!base64"));
        Assert.Equal(string.Empty, SecretProtection.Unprotect("dpapi:" + Convert.ToBase64String(new byte[] { 1, 2, 3 })));
    }

    [Fact]
    public void Settings_SecretsReload_AndAreNotPlaintextOnDisk_OnWindows()
    {
        var service = new JsonSettingsService(_root);
        var settings = service.Current;
        settings.Notifications.TelegramBotToken = "tg-secret-token";
        settings.Notifications.SmtpPassword = "smtp-secret-password";
        Assert.True(service.Save(settings).Valid);

        var raw = File.ReadAllText(Path.Combine(_root, "settings.json"));
        if (SecretProtection.IsSupported)
        {
            Assert.DoesNotContain("tg-secret-token", raw);
            Assert.DoesNotContain("smtp-secret-password", raw);
            Assert.Contains("dpapi:", raw);
        }

        var reloaded = new JsonSettingsService(_root);
        Assert.Equal("tg-secret-token", reloaded.Current.Notifications.TelegramBotToken);
        Assert.Equal("smtp-secret-password", reloaded.Current.Notifications.SmtpPassword);
    }

    [Fact]
    public void Settings_LegacyPlaintextFile_IsMigratedOnLoad()
    {
        // A pre-v1.8.0 settings file: secrets in plain text.
        var legacy = new AppSettings();
        legacy.Notifications.TelegramBotToken = "legacy-token";
        legacy.Notifications.SmtpPassword = "legacy-password";
        File.WriteAllText(Path.Combine(_root, "settings.json"),
            JsonSerializer.Serialize(legacy, AppSettings.JsonOptions));

        var service = new JsonSettingsService(_root);
        Assert.Equal("legacy-token", service.Current.Notifications.TelegramBotToken);
        Assert.Equal("legacy-password", service.Current.Notifications.SmtpPassword);

        // Construction migrated the file: no plain-text secrets remain on disk.
        var raw = File.ReadAllText(Path.Combine(_root, "settings.json"));
        if (SecretProtection.IsSupported)
        {
            Assert.DoesNotContain("legacy-token", raw);
            Assert.DoesNotContain("legacy-password", raw);
        }
    }
}
