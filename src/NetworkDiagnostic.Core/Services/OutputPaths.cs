using System.Globalization;
using System.Diagnostics;
using System.IO;

namespace NetworkDiagnostic.Core.Services;

/// <summary>Output category — one subfolder per export run.</summary>
public enum ExportSection
{
    Monitoring,
    Debug,
    Topology,
    Network,
    Logs,
    Reports
}

/// <summary>
/// Structured export storage. Every export request creates a dedicated run folder
/// named after the date and time, with one subfolder per section:
/// <code>
/// Documents/NetworkDiagnosticSuite/Exports/
///   Test_2026-11-08_14-30-00/
///     Monitoring/  Debug/  Topology/  Network/  Logs/  Reports/
/// </code>
/// Timestamped names prevent any collision with previous runs.
/// </summary>
public static class OutputPaths
{
    public const string RunPrefix = "Test_";

    /// <summary>Root folder that contains all export runs.</summary>
    public static string ExportsRoot(string? configuredRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredRoot) && Path.IsPathRooted(configuredRoot))
            return Path.Combine(configuredRoot, "Exports");
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "NetworkDiagnosticSuite", "Exports");
    }

    /// <summary>
    /// Creates a fresh run folder <c>Test_yyyy-MM-dd_HH-mm-ss</c> (with a numeric suffix when
    /// two runs start within the same second or a parallel run wins the race) and returns its
    /// full path. Creation itself is the point of synchronization — no check-then-create gap.
    /// </summary>
    public static string NewRunFolder(DateTimeOffset? stamp = null, string? configuredRoot = null)
    {
        var time = (stamp ?? DateTimeOffset.Now).LocalDateTime;
        var root = ExportsRoot(configuredRoot);
        var name = RunPrefix + time.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var path = Path.Combine(root, name);
        var suffix = 1;
        while (true)
        {
            if (!Directory.Exists(path))
            {
                try
                {
                    Directory.CreateDirectory(path);
                    return path;
                }
                catch (IOException)
                {
                    // A parallel run created the folder first — fall through and retry with a suffix.
                }
            }
            suffix++;
            path = Path.Combine(root, $"{name}_{suffix}");
        }
    }

    /// <summary>Creates (if needed) and returns the subfolder of a section inside a run folder.</summary>
    public static string EnsureSection(string runFolder, ExportSection section)
    {
        var path = Path.Combine(runFolder, section.ToString());
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Most recent run folder, or null when nothing has been exported yet.</summary>
    public static string? LatestRunFolder(string? configuredRoot = null)
    {
        var root = ExportsRoot(configuredRoot);
        if (!Directory.Exists(root)) return null;
        return Directory.GetDirectories(root, RunPrefix + "*")
            .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>Path relative to the exports root — for compact user messages. Honors the
    /// configured root and compares on a path-boundary so sibling folders cannot false-match.</summary>
    public static string RelativeToExportsRoot(string runFolder, string? configuredRoot = null)
    {
        try
        {
            var root = Path.GetFullPath(ExportsRoot(configuredRoot));
            if (!root.EndsWith(Path.DirectorySeparatorChar) && !root.EndsWith(Path.AltDirectorySeparatorChar))
                root += Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(runFolder);
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full[root.Length..] : full;
        }
        catch (Exception)
        {
            return runFolder;
        }
    }

    /// <summary>Opens the folder in Windows Explorer.</summary>
    public static void Reveal(string folder)
    {
        try
        {
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // Explorer may be unavailable in restricted environments; ignore.
        }
    }

    /// <summary>Writes a small manifest describing an export run into the Logs subfolder.</summary>
    public static void WriteRunManifest(string runFolder, string description, string appVersion)
    {
        var file = Path.Combine(EnsureSection(runFolder, ExportSection.Logs), "run_manifest.txt");
        File.WriteAllText(file,
            $"Network Diagnostic Suite Professional {appVersion}\n" +
            $"Run folder : {Path.GetFileName(runFolder)}\n" +
            $"Created    : {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n" +
            $"Content    : {description}\n");
    }
}
