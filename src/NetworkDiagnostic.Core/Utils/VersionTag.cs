using System.Globalization;

namespace NetworkDiagnostic.Core.Utils;

/// <summary>Parses release tags ("v1.4.0", "V2.0", "1.4.1-beta") into comparable versions.</summary>
public static class VersionTag
{
    /// <summary>Extracts the first numeric triple inside the tag; returns false when absent.</summary>
    public static bool TryParse(string? tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag)) return false;
        var match = System.Text.RegularExpressions.Regex.Match(
            tag, @"(\d+)(?:\.(\d+))?(?:\.(\d+))?", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (!match.Success) return false;
        var major = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var minor = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        var build = match.Groups[3].Success ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
        try { version = new Version(major, minor, build); return true; }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    /// <summary>True when the tag represents a version strictly newer than <paramref name="current"/>.</summary>
    public static bool IsNewer(string? tag, Version current) =>
        TryParse(tag, out var parsed) && parsed > current;
}
