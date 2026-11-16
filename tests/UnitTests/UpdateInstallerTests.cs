using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NetworkDiagnostic.Core.Utils;
using Xunit;

namespace UnitTests;

public sealed class UpdateInstallerTests
{
    // SHA-256 of the ASCII bytes of "abc" (the well-known NIST test vector).
    private const string AbcSha256 = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
    private const string EmptySha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    private static JsonDocument ReleaseJson(params (string Name, string Url)[] assets)
    {
        var payload = new
        {
            tag_name = "v2.0.0",
            assets = assets.Select(a => new { name = a.Name, browser_download_url = a.Url }).ToArray()
        };
        return JsonDocument.Parse(JsonSerializer.Serialize(payload));
    }

    private static string AssetUrl(string name) => $"https://example.test/releases/{name}";

    // ----- SelectInstallerAssets -----

    [Fact]
    public void SelectInstallerAssets_FindsInstallerAndChecksumPair()
    {
        using var doc = ReleaseJson(
            ("release-notes.txt", AssetUrl("release-notes.txt")),
            ("NetworkDiagnosticSuite-Setup-2.0.0.exe", AssetUrl("NetworkDiagnosticSuite-Setup-2.0.0.exe")),
            ("NetworkDiagnosticSuite-Setup-2.0.0.exe.sha256", AssetUrl("NetworkDiagnosticSuite-Setup-2.0.0.exe.sha256")));

        var (name, installerUrl, checksumUrl) = UpdateInstaller.SelectInstallerAssets(doc.RootElement);

        Assert.Equal("NetworkDiagnosticSuite-Setup-2.0.0.exe", name);
        Assert.Equal(AssetUrl("NetworkDiagnosticSuite-Setup-2.0.0.exe"), installerUrl);
        Assert.Equal(AssetUrl("NetworkDiagnosticSuite-Setup-2.0.0.exe.sha256"), checksumUrl);
    }

    [Theory]
    [InlineData("1.9.0")]
    [InlineData("2.0.0")]
    [InlineData("10.12.3")]
    [InlineData("3.0.0-beta.1")]
    public void SelectInstallerAssets_MatchesAnyVersion(string version)
    {
        var exe = $"NetworkDiagnosticSuite-Setup-{version}.exe";
        var sha = exe + ".sha256";
        using var doc = ReleaseJson((exe, AssetUrl(exe)), (sha, AssetUrl(sha)));

        var (name, installerUrl, checksumUrl) = UpdateInstaller.SelectInstallerAssets(doc.RootElement);

        Assert.Equal(exe, name);
        Assert.Equal(AssetUrl(exe), installerUrl);
        Assert.Equal(AssetUrl(sha), checksumUrl);
    }

    [Fact]
    public void SelectInstallerAssets_AcceptsChecksumNamedWithoutExeSuffix()
    {
        using var doc = ReleaseJson(
            ("NetworkDiagnosticSuite-Setup-2.1.0.exe", AssetUrl("NetworkDiagnosticSuite-Setup-2.1.0.exe")),
            ("NetworkDiagnosticSuite-Setup-2.1.0.sha256", AssetUrl("NetworkDiagnosticSuite-Setup-2.1.0.sha256")));

        var (_, _, checksumUrl) = UpdateInstaller.SelectInstallerAssets(doc.RootElement);

        Assert.Equal(AssetUrl("NetworkDiagnosticSuite-Setup-2.1.0.sha256"), checksumUrl);
    }

    [Fact]
    public void SelectInstallerAssets_MissingChecksum_ReturnsNullChecksumOnly()
    {
        using var doc = ReleaseJson(
            ("NetworkDiagnosticSuite-Setup-2.0.0.exe", AssetUrl("NetworkDiagnosticSuite-Setup-2.0.0.exe")));

        var (name, installerUrl, checksumUrl) = UpdateInstaller.SelectInstallerAssets(doc.RootElement);

        Assert.Equal("NetworkDiagnosticSuite-Setup-2.0.0.exe", name);
        Assert.Equal(AssetUrl("NetworkDiagnosticSuite-Setup-2.0.0.exe"), installerUrl);
        Assert.Null(checksumUrl);
    }

    [Fact]
    public void SelectInstallerAssets_MissingInstaller_ReturnsAllNulls()
    {
        using var doc = ReleaseJson(
            ("NetworkDiagnosticSuite-Setup-2.0.0.exe.sha256", AssetUrl("NetworkDiagnosticSuite-Setup-2.0.0.exe.sha256")),
            ("release-notes.txt", AssetUrl("release-notes.txt")));

        var (name, installerUrl, checksumUrl) = UpdateInstaller.SelectInstallerAssets(doc.RootElement);

        Assert.Null(name);
        Assert.Null(installerUrl);
        Assert.Null(checksumUrl);
    }

    [Fact]
    public void SelectInstallerAssets_IgnoresUnrelatedAssets()
    {
        using var doc = ReleaseJson(
            ("NetworkDiagnosticSuiteProfessional.exe", AssetUrl("NetworkDiagnosticSuiteProfessional.exe")),
            ("NetworkDiagnosticSuite-Setup-2.0.0.zip", AssetUrl("NetworkDiagnosticSuite-Setup-2.0.0.zip")),
            ("NetworkDiagnosticSuite-Setup.exe", AssetUrl("NetworkDiagnosticSuite-Setup.exe")),
            ("OtherApp-Setup-2.0.0.exe", AssetUrl("OtherApp-Setup-2.0.0.exe")),
            ("OtherApp-Setup-2.0.0.exe.sha256", AssetUrl("OtherApp-Setup-2.0.0.exe.sha256")));

        var (name, installerUrl, checksumUrl) = UpdateInstaller.SelectInstallerAssets(doc.RootElement);

        Assert.Null(name);
        Assert.Null(installerUrl);
        Assert.Null(checksumUrl);
    }

    [Fact]
    public void SelectInstallerAssets_PicksHighestVersionWhenSeveralInstallers()
    {
        using var doc = ReleaseJson(
            ("NetworkDiagnosticSuite-Setup-1.9.0.exe", AssetUrl("NetworkDiagnosticSuite-Setup-1.9.0.exe")),
            ("NetworkDiagnosticSuite-Setup-1.9.0.exe.sha256", AssetUrl("NetworkDiagnosticSuite-Setup-1.9.0.exe.sha256")),
            ("NetworkDiagnosticSuite-Setup-2.0.0.exe", AssetUrl("NetworkDiagnosticSuite-Setup-2.0.0.exe")),
            ("NetworkDiagnosticSuite-Setup-2.0.0.exe.sha256", AssetUrl("NetworkDiagnosticSuite-Setup-2.0.0.exe.sha256")));

        var (name, _, checksumUrl) = UpdateInstaller.SelectInstallerAssets(doc.RootElement);

        Assert.Equal("NetworkDiagnosticSuite-Setup-2.0.0.exe", name);
        Assert.Equal(AssetUrl("NetworkDiagnosticSuite-Setup-2.0.0.exe.sha256"), checksumUrl);
    }

    [Fact]
    public void SelectInstallerAssets_NoAssetsProperty_ReturnsAllNulls()
    {
        using var doc = JsonDocument.Parse("""{"tag_name":"v2.0.0"}""");

        var (name, installerUrl, checksumUrl) = UpdateInstaller.SelectInstallerAssets(doc.RootElement);

        Assert.Null(name);
        Assert.Null(installerUrl);
        Assert.Null(checksumUrl);
    }

    [Fact]
    public void SelectInstallerAssets_EmptyAssets_ReturnsAllNulls()
    {
        using var doc = ReleaseJson();

        var (name, installerUrl, checksumUrl) = UpdateInstaller.SelectInstallerAssets(doc.RootElement);

        Assert.Null(name);
        Assert.Null(installerUrl);
        Assert.Null(checksumUrl);
    }

    // ----- ParseSha256File -----

    [Fact]
    public void ParseSha256File_HashAndFilenameFormat()
    {
        // The exact format the installer workflow writes: "<hash>  <filename>".
        var content = $"{AbcSha256}  NetworkDiagnosticSuite-Setup-2.0.0.exe";
        Assert.Equal(AbcSha256, UpdateInstaller.ParseSha256File(content));
    }

    [Fact]
    public void ParseSha256File_BareHashFormat()
    {
        Assert.Equal(AbcSha256, UpdateInstaller.ParseSha256File(AbcSha256));
        Assert.Equal(AbcSha256, UpdateInstaller.ParseSha256File($"  {AbcSha256}\r\n"));
    }

    [Fact]
    public void ParseSha256File_BinaryMarkerAndUppercaseHash()
    {
        var content = $"{AbcSha256.ToUpperInvariant()} *NetworkDiagnosticSuite-Setup-2.0.0.exe";
        var parsed = UpdateInstaller.ParseSha256File(content);
        Assert.NotNull(parsed);
        Assert.True(UpdateInstaller.IsHashMatch(AbcSha256, parsed));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a checksum file at all")]
    [InlineData("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015a")] // 63 hex chars
    [InlineData("zz7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")] // non-hex prefix
    public void ParseSha256File_Garbage_ReturnsNull(string? content) =>
        Assert.Null(UpdateInstaller.ParseSha256File(content));

    // ----- IsHashMatch -----

    [Theory]
    [InlineData(AbcSha256, AbcSha256, true)]
    [InlineData(AbcSha256, "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", true)]
    [InlineData("  " + AbcSha256 + " ", AbcSha256, true)]
    [InlineData(AbcSha256, EmptySha256, false)]
    [InlineData(null, AbcSha256, false)]
    [InlineData(AbcSha256, null, false)]
    [InlineData("", "", false)]
    public void IsHashMatch_ComparesCaseInsensitively(string? expected, string? actual, bool result) =>
        Assert.Equal(result, UpdateInstaller.IsHashMatch(expected, actual));

    // ----- VerifyFileHashAsync -----

    private static async Task<string> WriteTempFileAsync(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ndsp-update-test-{Guid.NewGuid():N}.bin");
        await File.WriteAllBytesAsync(path, bytes);
        return path;
    }

    [Fact]
    public async Task VerifyFileHashAsync_KnownContent_MatchesKnownHash()
    {
        var path = await WriteTempFileAsync(Encoding.ASCII.GetBytes("abc"));
        try
        {
            // Cross-check the constant against the framework before trusting it below.
            Assert.Equal(AbcSha256, Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes("abc"))).ToLowerInvariant());
            Assert.True(await UpdateInstaller.VerifyFileHashAsync(path, AbcSha256));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task VerifyFileHashAsync_UppercaseExpectedHash_Matches()
    {
        var path = await WriteTempFileAsync(Encoding.ASCII.GetBytes("abc"));
        try
        {
            Assert.True(await UpdateInstaller.VerifyFileHashAsync(path, AbcSha256.ToUpperInvariant()));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task VerifyFileHashAsync_WrongHash_DoesNotMatch()
    {
        var path = await WriteTempFileAsync(Encoding.ASCII.GetBytes("abc"));
        try
        {
            Assert.False(await UpdateInstaller.VerifyFileHashAsync(path, EmptySha256));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task VerifyFileHashAsync_EmptyFile_MatchesEmptyHash()
    {
        var path = await WriteTempFileAsync([]);
        try
        {
            Assert.True(await UpdateInstaller.VerifyFileHashAsync(path, EmptySha256));
            Assert.False(await UpdateInstaller.VerifyFileHashAsync(path, AbcSha256));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task VerifyFileHashAsync_MissingFileOrBlankHash_ReturnsFalse()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"ndsp-update-test-{Guid.NewGuid():N}.bin");
        Assert.False(await UpdateInstaller.VerifyFileHashAsync(missing, AbcSha256));

        var path = await WriteTempFileAsync(Encoding.ASCII.GetBytes("abc"));
        try
        {
            Assert.False(await UpdateInstaller.VerifyFileHashAsync(path, null));
            Assert.False(await UpdateInstaller.VerifyFileHashAsync(path, "   "));
        }
        finally { File.Delete(path); }
    }
}
