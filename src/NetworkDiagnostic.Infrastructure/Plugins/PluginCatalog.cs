using System.IO;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Plugins;

namespace NetworkDiagnostic.Infrastructure.Plugins;

/// <summary>One discovered plugin file: the parsed manifest (null when the file
/// could not be used), where it came from, and every problem found with it.
/// An entry with a non-null <see cref="Manifest"/> and no <see cref="Errors"/>
/// is runnable (subject to the two enable gates checked by
/// <see cref="PluginRunner"/>); any other entry was skipped with the reason
/// recorded here — discovery never throws over a bad file.</summary>
public sealed record PluginDescriptor(
    PluginManifest? Manifest,
    string SourcePath,
    IReadOnlyList<string> Errors)
{
    /// <summary>True when the manifest parsed and validated cleanly.</summary>
    public bool IsValid => Manifest is not null && Errors.Count == 0;

    /// <summary>Manifest id when valid, otherwise the file name — for lists and logs.</summary>
    public string DisplayName => Manifest?.Id ?? Path.GetFileName(SourcePath);
}

/// <summary>
/// Discovers plugin manifests in the plugins folder. Path resolution mirrors
/// <see cref="Settings.JsonSettingsService"/>: relative folders resolve under
/// the app data directory
/// (<c>%AppData%/NetworkDiagnosticSuiteProfessional</c>), absolute folders are
/// used as-is. Only top-level <c>*.json</c> files are considered; anything else
/// in the folder (scripts the manifests point at, notes, …) is ignored.
/// </summary>
public sealed class PluginCatalog
{
    private readonly PluginSettings _settings;
    private readonly string _appDataDirectory;

    /// <param name="settings">Plugin settings whose <see cref="PluginSettings.Folder"/>
    /// the parameterless <see cref="Discover()"/> uses. Defaults to a fresh
    /// <see cref="PluginSettings"/> (folder "plugins").</param>
    /// <param name="appDataDirectory">App data directory override (tests); defaults to
    /// the same directory <see cref="Settings.JsonSettingsService"/> uses.</param>
    public PluginCatalog(PluginSettings? settings = null, string? appDataDirectory = null)
    {
        _settings = settings ?? new PluginSettings();
        _appDataDirectory = appDataDirectory ?? DefaultAppDataDirectory();
    }

    /// <summary>The settings this catalog was built with.</summary>
    public PluginSettings Settings => _settings;

    /// <summary>The app data directory relative folders resolve under.</summary>
    public string AppDataDirectory => _appDataDirectory;

    /// <summary>The app data directory used by the app (settings, database):
    /// <c>Environment.SpecialFolder.ApplicationData</c> +
    /// "NetworkDiagnosticSuiteProfessional" — identical to the default
    /// <see cref="Settings.JsonSettingsService"/> directory.</summary>
    public static string DefaultAppDataDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "NetworkDiagnosticSuiteProfessional");

    /// <summary>
    /// Resolves a configured plugins folder to a full path: an absolute
    /// <paramref name="folder"/> is used as-is; a relative one (including the
    /// default "plugins") is placed under <paramref name="appDataDirectory"/>
    /// (or the default app data directory when that is null). A null/blank
    /// folder means the <see cref="PluginSettings.Folder"/> default, "plugins".
    /// </summary>
    public static string ResolveFolder(string? folder, string? appDataDirectory = null)
    {
        var name = string.IsNullOrWhiteSpace(folder) ? new PluginSettings().Folder : folder.Trim();
        if (Path.IsPathFullyQualified(name))
            return Path.GetFullPath(name);
        var root = appDataDirectory ?? DefaultAppDataDirectory();
        return Path.GetFullPath(Path.Combine(root, name));
    }

    /// <summary>Discovers manifests in the configured folder
    /// (<see cref="PluginSettings.Folder"/> from the constructor settings).</summary>
    public IReadOnlyList<PluginDescriptor> Discover() => Discover(_settings);

    /// <summary>Discovers manifests in the folder named by <paramref name="settings"/>.</summary>
    public IReadOnlyList<PluginDescriptor> Discover(PluginSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Discover(settings.Folder);
    }

    /// <summary>
    /// Discovers manifests in <paramref name="folder"/> (absolute, or relative
    /// under the app data directory — see <see cref="ResolveFolder"/>). Returns
    /// one descriptor per <c>*.json</c> file, ordered by file name: valid
    /// manifests with an empty error list, broken files with a null manifest and
    /// the recorded errors. A missing or unreadable folder yields an empty list.
    /// Never throws.
    /// </summary>
    public IReadOnlyList<PluginDescriptor> Discover(string folder)
    {
        var resolved = ResolveFolder(folder, _appDataDirectory);
        string[] files;
        try
        {
            if (!Directory.Exists(resolved)) return [];
            files = Directory.GetFiles(resolved, "*.json", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        var descriptors = new List<PluginDescriptor>(files.Length);
        foreach (var file in files)
            descriptors.Add(LoadDescriptor(file));
        return descriptors;
    }

    private static PluginDescriptor LoadDescriptor(string file)
    {
        string json;
        try
        {
            json = File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new PluginDescriptor(null, file, [$"Plugin manifest could not be read: {ex.Message}"]);
        }
        if (PluginManifest.TryParse(json, out var manifest, out var errors))
            return new PluginDescriptor(manifest, file, []);
        // Invalid manifests are skipped: no manifest, errors recorded.
        return new PluginDescriptor(null, file, errors);
    }
}
