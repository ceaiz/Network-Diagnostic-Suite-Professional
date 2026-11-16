using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetworkDiagnostic.Core.Utils;

/// <summary>
/// Pure, testable helpers for the real auto-update flow: picking the installer and
/// checksum assets out of a GitHub release, parsing a <c>.sha256</c> file, and verifying a
/// downloaded file against its expected SHA-256. This type performs no network or UI work
/// of its own — downloading and launching live in the GUI's <c>UpdateService</c>, and an
/// update is only ever downloaded or launched after an explicit user action.
/// </summary>
public static class UpdateInstaller
{
    /// <summary>File-name prefix of the installer published by the installer workflow.</summary>
    public const string InstallerPrefix = "NetworkDiagnosticSuite-Setup-";

    private static readonly Regex Sha256Pattern = new(
        @"(?<![0-9a-fA-F])([0-9a-fA-F]{64})(?![0-9a-fA-F])",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Selects the installer asset (<c>NetworkDiagnosticSuite-Setup-&lt;version&gt;.exe</c>) and its
    /// matching checksum asset from a GitHub release JSON root (the element that carries the
    /// <c>assets</c> array). The checksum asset is the one named <c>&lt;installer&gt;.sha256</c>;
    /// the <c>&lt;installer-without-.exe&gt;.sha256</c> spelling is accepted as a fallback.
    /// Unrelated assets are ignored. Any piece that is not published comes back <see langword="null"/>;
    /// when several installers are present the highest version wins.
    /// </summary>
    public static (string? InstallerName, string? InstallerUrl, string? ChecksumUrl) SelectInstallerAssets(JsonElement releaseRoot)
    {
        if (releaseRoot.ValueKind != JsonValueKind.Object ||
            !releaseRoot.TryGetProperty("assets", out var assets) ||
            assets.ValueKind != JsonValueKind.Array)
        {
            return (null, null, null);
        }

        string? installerName = null;
        string? installerUrl = null;
        var installerVersion = new Version(0, 0, 0);
        string? exactChecksumUrl = null;
        string? stemChecksumUrl = null;

        // First pass: locate the installer assets so the checksum names can be matched against them.
        var assetList = new List<(string Name, string Url)>();
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
            var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) continue;
            assetList.Add((name, url));

            if (!IsInstallerName(name, out var version)) continue;
            if (installerName is null || version > installerVersion)
            {
                installerName = name;
                installerUrl = url;
                installerVersion = version;
            }
        }

        if (installerName is null) return (null, null, null);

        var stemName = installerName[..^".exe".Length];
        foreach (var (name, url) in assetList)
        {
            if (exactChecksumUrl is null &&
                string.Equals(name, installerName + ".sha256", StringComparison.OrdinalIgnoreCase))
            {
                exactChecksumUrl = url;
            }
            else if (stemChecksumUrl is null &&
                     string.Equals(name, stemName + ".sha256", StringComparison.OrdinalIgnoreCase))
            {
                stemChecksumUrl = url;
            }
        }

        return (installerName, installerUrl, exactChecksumUrl ?? stemChecksumUrl);
    }

    /// <summary>True when <paramref name="name"/> is a <c>NetworkDiagnosticSuite-Setup-&lt;version&gt;.exe</c> asset name.</summary>
    private static bool IsInstallerName(string name, out Version version)
    {
        version = new Version(0, 0, 0);
        if (!name.StartsWith(InstallerPrefix, StringComparison.OrdinalIgnoreCase) ||
            !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".exe.sha256", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var versionPart = name[InstallerPrefix.Length..^".exe".Length];
        return versionPart.Length > 0 && VersionTag.TryParse(versionPart, out version);
    }

    /// <summary>
    /// Extracts the SHA-256 hash from <c>.sha256</c> file content, accepting both the
    /// <c>"&lt;hash&gt;  &lt;filename&gt;"</c> format the installer workflow writes and a bare hash
    /// (either case, optionally surrounded by whitespace). Returns <see langword="null"/> when the
    /// content holds no standalone 64-hex-character hash.
    /// </summary>
    public static string? ParseSha256File(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        var match = Sha256Pattern.Match(content);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>Compares two SHA-256 hex strings, ignoring case and surrounding whitespace.</summary>
    public static bool IsHashMatch(string? expected, string? actual)
    {
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrWhiteSpace(actual)) return false;
        return string.Equals(expected.Trim(), actual.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Streams the file at <paramref name="path"/> through SHA-256 and reports whether the result
    /// matches <paramref name="expectedHash"/> (case-insensitive). A missing or unreadable file, or a
    /// blank expected hash, is a non-match rather than an error.
    /// </summary>
    public static async Task<bool> VerifyFileHashAsync(string path, string? expectedHash, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(expectedHash) || string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            await using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 81920, useAsync: true);
            using var sha = SHA256.Create();
            var hash = await sha.ComputeHashAsync(stream, cancellationToken);
            return IsHashMatch(expectedHash, Convert.ToHexString(hash));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
