using System.Text.RegularExpressions;

namespace NetworkDiagnostic.Core.Utils;

/// <summary>Parses release tags ("v1.3.0", "V2.0", "1.4.1-beta") into comparable versions.</summary>
public static partial class VersionTag
{
    public static string? Parse(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var cleaned = tag.Trim().TrimStart('v', 'V');
        var match = TagPattern().Match(cleaned);
        if (!match.Success) return null;
        var candidate = match.Value;
        if (candidate.Count(c => c == '.') == 1) candidate += ".0";
        return Version.TryParse(candidate, out var version) ? version.ToString(3) : null;
    }

    [GeneratedRegex(@"^\d+\.\d+(\.\d+)?")]
    private static partial Regex TagPattern();
}
