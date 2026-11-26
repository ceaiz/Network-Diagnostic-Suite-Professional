using System.Text.Json;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Infrastructure.Settings;
using Xunit;

namespace IntegrationTests;

/// <summary>Stored credentials (SNMP community strings and v3 passwords) are
/// DPAPI-protected at rest in settings.json, legacy plain-text files migrate
/// on load, and nothing about the in-memory model changes. DPAPI itself is
/// Windows-only; on other platforms protection is a documented pass-through,
/// so the disk assertions are conditional and the round-trip assertions run
/// everywhere. v2.8.0: the former notification credential is gone with its
/// channel; the SNMP credentials are the remaining protected values, and
/// settings-profile snapshots get exactly the same protection via the
/// settings service's recursion into snapshots.</summary>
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
        const string secret = "s3cret-community-value";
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
        settings.SnmpDevices.Add(new SnmpDevice
        {
            Name = "core-switch", Host = "192.168.1.2",
            Community = "secret-community", AuthPassword = "secret-auth-pass", PrivPassword = "secret-priv-pass"
        });
        Assert.True(service.Save(settings).Valid);

        var raw = File.ReadAllText(Path.Combine(_root, "settings.json"));
        if (SecretProtection.IsSupported)
        {
            Assert.DoesNotContain("secret-community", raw);
            Assert.DoesNotContain("secret-auth-pass", raw);
            Assert.DoesNotContain("secret-priv-pass", raw);
            Assert.Contains("dpapi:", raw);
        }

        var reloaded = new JsonSettingsService(_root);
        var device = Assert.Single(reloaded.Current.SnmpDevices);
        Assert.Equal("secret-community", device.Community);
        Assert.Equal("secret-auth-pass", device.AuthPassword);
        Assert.Equal("secret-priv-pass", device.PrivPassword);
    }

    [Fact]
    public void Settings_LegacyPlaintextFile_IsMigratedOnLoad()
    {
        // A pre-v1.8.0 settings file: secrets in plain text.
        var legacy = new AppSettings();
        legacy.SnmpDevices.Add(new SnmpDevice
        {
            Name = "core-switch", Host = "192.168.1.2", Community = "legacy-community"
        });
        File.WriteAllText(Path.Combine(_root, "settings.json"),
            JsonSerializer.Serialize(legacy, AppSettings.JsonOptions));

        var service = new JsonSettingsService(_root);
        Assert.Equal("legacy-community", Assert.Single(service.Current.SnmpDevices).Community);

        // Construction migrated the file: no plain-text secrets remain on disk.
        var raw = File.ReadAllText(Path.Combine(_root, "settings.json"));
        if (SecretProtection.IsSupported)
        {
            Assert.DoesNotContain("legacy-community", raw);
        }
    }

    [Fact]
    public void SettingsProfileSnapshot_SecretsAreProtectedAndReload()
    {
        // v2.7.0 (§2.5) + v2.8.0: profile snapshots are full AppSettings
        // copies; their SNMP credentials must be DPAPI-protected at rest
        // exactly like the live settings (the settings service recurses into
        // snapshots), and must round-trip back to plaintext in memory.
        var service = new JsonSettingsService(_root);
        var settings = service.Current;
        var snapshot = new AppSettings();
        snapshot.SnmpDevices.Add(new SnmpDevice
        {
            Name = "profile-switch", Host = "192.168.1.3", Community = "profile-community"
        });
        settings.SettingsProfiles.Add(new SettingsProfile { Name = "Office", Settings = snapshot });
        Assert.True(service.Save(settings).Valid);

        var raw = File.ReadAllText(Path.Combine(_root, "settings.json"));
        if (SecretProtection.IsSupported)
        {
            Assert.DoesNotContain("profile-community", raw);
            Assert.Contains("dpapi:", raw);
        }

        var reloaded = new JsonSettingsService(_root);
        var profile = Assert.Single(reloaded.Current.SettingsProfiles);
        Assert.Equal("profile-community",
            Assert.Single(profile.Settings.SnmpDevices).Community);
    }
}
