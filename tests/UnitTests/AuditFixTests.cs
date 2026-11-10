using System.IO;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Infrastructure.Settings;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>v1.5.1 audit fixes: settings validation extensions, atomic/corrupt-safe settings
/// storage, WHOIS hardening, GeoIP payload mapping, CommandLineRunner outcome distinction and
/// path-boundary-safe exports.</summary>
public sealed class AuditFixTests
{
    // ------------------------------------------------------------- InputValidator

    private static AppSettings ValidSettings() => new();

    [Fact]
    public void Default_settings_are_valid()
    {
        var (valid, error) = NetworkDiagnostic.Core.Validation.InputValidator.ValidateSettings(ValidSettings());
        Assert.True(valid, error);
    }

    [Fact]
    public void Negative_scoring_weight_is_rejected()
    {
        var s = ValidSettings();
        s.WeightLatency = -0.1;
        var (valid, error) = NetworkDiagnostic.Core.Validation.InputValidator.ValidateSettings(s);
        Assert.False(valid);
        Assert.Contains("latency", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void All_zero_scoring_weights_are_rejected()
    {
        var s = ValidSettings();
        s.WeightLatency = s.WeightPacketLoss = s.WeightJitter = s.WeightStability = s.WeightDns = s.WeightConnectivity = 0;
        var (valid, error) = NetworkDiagnostic.Core.Validation.InputValidator.ValidateSettings(s);
        Assert.False(valid);
        Assert.Contains("weight", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(100_001)]
    public void MaxChartPoints_outside_range_is_rejected(int points)
    {
        var s = ValidSettings();
        s.MaxChartPoints = points;
        Assert.False(NetworkDiagnostic.Core.Validation.InputValidator.ValidateSettings(s).Valid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(366)]
    public void CertExpiryWarningDays_outside_range_is_rejected(int days)
    {
        var s = ValidSettings();
        s.CertExpiryWarningDays = days;
        Assert.False(NetworkDiagnostic.Core.Validation.InputValidator.ValidateSettings(s).Valid);
    }

    [Fact]
    public void Null_char_in_report_directory_is_rejected()
    {
        var s = ValidSettings();
        s.ReportDirectory = "bad\0dir";
        var (valid, error) = NetworkDiagnostic.Core.Validation.InputValidator.ValidateSettings(s);
        Assert.False(valid);
        Assert.Contains("invalid characters", error);
    }

    [Fact]
    public void Empty_and_relative_report_directories_are_accepted()
    {
        var s = ValidSettings();
        s.ReportDirectory = "";
        Assert.True(NetworkDiagnostic.Core.Validation.InputValidator.ValidateSettings(s).Valid);
        s.ReportDirectory = "reports/sub";
        Assert.True(NetworkDiagnostic.Core.Validation.InputValidator.ValidateSettings(s).Valid);
    }

    [Fact]
    public void Bad_probe_targets_are_rejected()
    {
        var s = ValidSettings();
        s.HttpProbeUrl = "ftp://example.com";
        Assert.False(NetworkDiagnostic.Core.Validation.InputValidator.ValidateSettings(s).Valid);
        s = ValidSettings();
        s.DnsProbeHost = "bad host!";
        Assert.False(NetworkDiagnostic.Core.Validation.InputValidator.ValidateSettings(s).Valid);
        s = ValidSettings();
        s.InternetProbeHost = "1.1.1.1";
        s.DnsProbeHost = "cloudflare.com";
        s.HttpProbeUrl = "https://www.cloudflare.com";
        Assert.True(NetworkDiagnostic.Core.Validation.InputValidator.ValidateSettings(s).Valid);
    }

    // ------------------------------------------------------------- JsonSettingsService

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ndsp-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Save_is_atomic_and_survives_reload()
    {
        var dir = TempDir();
        try
        {
            var service = new JsonSettingsService(dir);
            var settings = new AppSettings { DashboardPort = 9099, InternetProbeHost = "9.9.9.9" };
            var (valid, error) = service.Save(settings);
            Assert.True(valid, error);
            Assert.False(Directory.GetFiles(dir, "*.tmp").Length > 0, "no temp file is left behind");

            var reloaded = new JsonSettingsService(dir).Current;
            Assert.Equal(9099, reloaded.DashboardPort);
            Assert.Equal("9.9.9.9", reloaded.InternetProbeHost);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void Corrupt_settings_file_falls_back_to_defaults_and_is_preserved()
    {
        var dir = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, AppSettings.FileName), "{ this is not json !!!");
            var service = new JsonSettingsService(dir);
            Assert.Equal(8787, service.Current.DashboardPort); // default
            Assert.True(File.Exists(Path.Combine(dir, AppSettings.FileName + ".corrupt")));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void Reset_restores_defaults_and_honors_validation()
    {
        var dir = TempDir();
        try
        {
            var service = new JsonSettingsService(dir);
            service.Save(new AppSettings { DashboardPort = 9191 });
            var defaults = service.Reset();
            Assert.Equal(8787, defaults.DashboardPort);
            Assert.Equal(8787, new JsonSettingsService(dir).Current.DashboardPort);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // ------------------------------------------------------------- Whois hardening

    [Theory]
    [InlineData("example.com", true)]
    [InlineData("EXAMPLE.COM", true)]
    [InlineData("a-b.example.co.uk", true)]
    [InlineData("", false)]
    [InlineData("no spaces allowed.com", false)]
    [InlineData("bad!.com", false)]
    [InlineData("control\tchar.com", false)]
    [InlineData("-leadinghyphen.com", false)]
    [InlineData("double..dot.com", false)]
    [InlineData("no-tld", false)]
    public void Whois_queries_are_validated(string query, bool expectedValid)
    {
        Assert.Equal(expectedValid, WhoisService.ValidateQuery(query).Valid);
    }

    [Fact]
    public void Internationalized_domain_names_are_accepted()
    {
        Assert.True(WhoisService.ValidateQuery("مثال.ایران").Valid);
    }

    [Theory]
    [InlineData("whois.verisign-grs.com", true)]
    [InlineData("whois.iana.org", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.1.1", false)]
    [InlineData("localhost", false)]
    [InlineData("no-dot-host", false)]
    [InlineData("", false)]
    public void Referral_hosts_must_be_safe_hostnames(string host, bool expectedAllowed)
    {
        Assert.Equal(expectedAllowed, WhoisService.IsAllowedReferralHost(host));
    }

    // ------------------------------------------------------------- GeoIP mapping

    [Fact]
    public void IpWhoIs_payload_is_mapped()
    {
        const string json = """
            {"ip":"1.1.1.1","success":true,"country":"Australia","country_code":"AU",
             "region":"Queensland","city":"Brisbane","timezone":{"id":"Australia/Brisbane","abbr":"AEST"},
             "connection":{"asn":13335,"org":"APNIC and Cloudflare DNS Ads project","isp":"Cloudflare, Inc","domain":"cloudflare.com"},
             "latitude":-27.47,"longitude":153.02}
            """;
        var info = GeoIpService.Parse("1.1.1.1", System.Text.Json.JsonDocument.Parse(json).RootElement);
        Assert.Null(info.Error);
        Assert.Equal("Australia", info.Country);
        Assert.Equal("AU", info.CountryCode);
        Assert.Equal("Brisbane", info.City);
        Assert.Equal("Australia/Brisbane", info.Timezone);
        Assert.Equal("Cloudflare, Inc", info.Isp);
        Assert.Equal("AS13335", info.AsNumber);
        Assert.Equal(-27.47, info.Latitude);
        Assert.Equal(153.02, info.Longitude);
    }

    [Fact]
    public void IpWhoIs_failure_payload_reports_an_error()
    {
        const string json = """
            {"ip":"999.999.999.999","success":false,"message":"Invalid IP address"}
            """;
        var info = GeoIpService.Parse("999.999.999.999", System.Text.Json.JsonDocument.Parse(json).RootElement);
        Assert.NotNull(info.Error);
        Assert.Contains("Invalid IP address", info.Error);
    }

    // ------------------------------------------------------------- CommandLineRunner

    [Fact]
    public async Task CommandLineRunner_distinguishes_timeout_from_empty_output()
    {
        // Long-running command with a tiny timeout → TimedOut = true.
        var slow = OperatingSystem.IsWindows()
            ? CommandLineRunner.Run("ping.exe", "127.0.0.1 -n 30 -w 1000", 300)
            : CommandLineRunner.Run("sleep", "30", 300);
        Assert.True(slow.TimedOut);
        Assert.False(slow.StartFailed);
        Assert.False(slow.HasOutput);

        await Task.Delay(150); // give the killed child a moment to die

        // Fast command with no output → completes, empty output, not timed out.
        var quick = OperatingSystem.IsWindows()
            ? CommandLineRunner.Run("cmd.exe", "/c exit 0", 5000)
            : CommandLineRunner.Run("true", "", 5000);
        Assert.False(quick.TimedOut);
        Assert.False(quick.StartFailed);
        Assert.False(quick.HasOutput);

        // Real output arrives intact.
        var withOutput = OperatingSystem.IsWindows()
            ? CommandLineRunner.Run("cmd.exe", "/c echo hello-audit", 5000)
            : CommandLineRunner.Run("echo", "hello-audit", 5000);
        Assert.False(withOutput.TimedOut);
        Assert.True(withOutput.HasOutput);
        Assert.Contains("hello-audit", withOutput.Output);
    }

    [Fact]
    public void CommandLineRunner_reports_start_failures()
    {
        var result = CommandLineRunner.Run("definitely-not-a-real-command-xyz", "", 2000);
        Assert.True(result.StartFailed);
        Assert.False(result.TimedOut);
    }

    // ------------------------------------------------------------- OutputPaths

    [Fact]
    public void RelativeToExportsRoot_is_boundary_safe_and_honors_the_configured_root()
    {
        var root = TempDir();
        try
        {
            var exports = Path.Combine(root, "Exports");
            var run = Path.Combine(exports, "Test_2026-11-10_10-00-00");
            Directory.CreateDirectory(run);

            Assert.Equal("Test_2026-11-10_10-00-00", OutputPaths.RelativeToExportsRoot(run, configuredRoot: root));

            // A sibling folder whose name merely starts with the root's name must NOT match.
            var siblingRoot = root + "2";
            var siblingRun = Path.Combine(siblingRoot, "Exports", "Test_2026-11-10_10-00-00");
            Directory.CreateDirectory(siblingRun);
            Assert.NotEqual("Test_2026-11-10_10-00-00", OutputPaths.RelativeToExportsRoot(siblingRun, configuredRoot: root));
            Assert.Contains("Exports", OutputPaths.RelativeToExportsRoot(siblingRun, configuredRoot: root));
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    public void NewRunFolder_retries_when_the_target_exists()
    {
        var root = TempDir();
        try
        {
            var stamp = new DateTimeOffset(2026, 11, 10, 10, 0, 0, TimeSpan.Zero);
            var first = OutputPaths.NewRunFolder(stamp, configuredRoot: root);
            var second = OutputPaths.NewRunFolder(stamp, configuredRoot: root);
            Assert.NotEqual(first, second);
            Assert.EndsWith("_2", Path.GetFileName(second));
            Assert.True(Directory.Exists(first) && Directory.Exists(second));
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
