using System.Text.Json;

namespace NetworkDiagnostic.Core.Options;

/// <summary>
/// One named settings profile (v2.7.0, Phase 2 §2.5): a full
/// <see cref="AppSettings"/> snapshot under a user-chosen name (e.g.
/// "Home" / "University"). This is NOT the older
/// <see cref="MonitoringProfile"/> — that only overrides probe targets and
/// thresholds for the monitor; a settings profile captures the ENTIRE
/// settings object. Profiles live inside <see cref="AppSettings"/> itself
/// (<see cref="AppSettings.SettingsProfiles"/> +
/// <see cref="AppSettings.ActiveSettingsProfileName"/>) so they persist
/// through the one existing settings file / ISettingsService save path —
/// no second store, no second file to keep in sync. A snapshot never
/// carries the profile registry itself (it is stripped on capture), so
/// snapshots cannot nest.
/// </summary>
public sealed class SettingsProfile
{
    public string Name { get; set; } = string.Empty;
    public AppSettings Settings { get; set; } = new();
}

/// <summary>Why a profile name was rejected.</summary>
public enum SettingsProfileNameError { None, Empty, Duplicate }

/// <summary>
/// Pure settings-profile operations (v2.7.0, Phase 2 §2.5). Every operation
/// takes the current <see cref="AppSettings"/>, works on a deep clone and
/// returns the new settings object to persist — nothing here does I/O, so
/// the caller keeps owning the save (ISettingsService.Save, whose
/// SettingsChanged event drives the live multi-target apply exactly as a
/// normal Settings save does). Name matching is trimmed + case-insensitive.
/// </summary>
public static class SettingsProfileManager
{
    /// <summary>Deep-clones a settings object via the app's own JSON
    /// options (the same round-trip the settings service and the support
    /// bundle already use for copies).</summary>
    public static AppSettings Clone(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return JsonSerializer.Deserialize<AppSettings>(
            JsonSerializer.Serialize(settings, AppSettings.JsonOptions), AppSettings.JsonOptions)
            ?? new AppSettings();
    }

    /// <summary>The snapshot stored for a profile: a deep clone of the
    /// current settings with the profile registry stripped (profiles do not
    /// nest, and the active-name marker belongs to the live settings only).</summary>
    public static AppSettings CaptureSnapshot(AppSettings current)
    {
        var snapshot = Clone(current);
        snapshot.SettingsProfiles = [];
        snapshot.ActiveSettingsProfileName = string.Empty;
        return snapshot;
    }

    /// <summary>Finds a profile by name (trimmed, case-insensitive).</summary>
    public static SettingsProfile? Find(AppSettings settings, string? name)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var wanted = name?.Trim();
        if (string.IsNullOrEmpty(wanted)) return null;
        return (settings.SettingsProfiles ?? []).FirstOrDefault(p =>
            p is not null && string.Equals(p.Name?.Trim(), wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Validates a candidate profile name: non-empty after trimming, and not
    /// already used by another profile (case-insensitive).
    /// <paramref name="excludingName"/> names the profile being renamed, so
    /// keeping its own name (or changing only its case) stays valid.
    /// </summary>
    public static SettingsProfileNameError ValidateName(AppSettings settings, string? name, string? excludingName = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return SettingsProfileNameError.Empty;
        var existing = Find(settings, trimmed);
        if (existing is not null
            && !string.Equals(existing.Name.Trim(), excludingName?.Trim(), StringComparison.OrdinalIgnoreCase))
            return SettingsProfileNameError.Duplicate;
        return SettingsProfileNameError.None;
    }

    /// <summary>Creates a profile capturing the current settings. The new
    /// profile does NOT become active — creating and switching are separate
    /// operations. Caller validates the name first
    /// (<see cref="ValidateName"/>); an invalid name throws.</summary>
    public static AppSettings Create(AppSettings current, string name)
    {
        var error = ValidateName(current, name);
        if (error != SettingsProfileNameError.None)
            throw new ArgumentException($"Invalid settings profile name ({error}).", nameof(name));
        var next = Clone(current);
        next.SettingsProfiles ??= [];
        next.SettingsProfiles.Add(new SettingsProfile { Name = name.Trim(), Settings = CaptureSnapshot(current) });
        return next;
    }

    /// <summary>Renames a profile. When the renamed profile is the active
    /// one, the persisted active name follows it. Returns null when no
    /// profile has <paramref name="oldName"/>; throws on an invalid new name.</summary>
    public static AppSettings? Rename(AppSettings current, string oldName, string newName)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (Find(current, oldName) is null) return null;
        var error = ValidateName(current, newName, excludingName: oldName);
        if (error != SettingsProfileNameError.None)
            throw new ArgumentException($"Invalid settings profile name ({error}).", nameof(newName));
        var next = Clone(current);
        var profile = Find(next, oldName)!;
        profile.Name = newName.Trim();
        if (string.Equals(next.ActiveSettingsProfileName?.Trim(), oldName.Trim(), StringComparison.OrdinalIgnoreCase))
            next.ActiveSettingsProfileName = newName.Trim();
        return next;
    }

    /// <summary>
    /// Deletes a profile. Returns null when no profile has that name.
    /// Deleting the ACTIVE profile never touches the live settings values —
    /// only the stored snapshot goes away and the active marker falls back
    /// to "" (the built-in "Default", i.e. the current values themselves).
    /// </summary>
    public static AppSettings? Delete(AppSettings current, string name)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (Find(current, name) is null) return null;
        var next = Clone(current);
        next.SettingsProfiles.RemoveAll(p =>
            p is not null && string.Equals(p.Name?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (string.Equals(next.ActiveSettingsProfileName?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase))
            next.ActiveSettingsProfileName = string.Empty;
        return next;
    }

    /// <summary>
    /// Builds the settings object a switch persists: the profile's snapshot
    /// becomes the live settings, with the profile registry carried over
    /// from the current settings and the active name set to the profile.
    /// Returns null when no profile has that name. Persisting the result
    /// through ISettingsService.Save is what applies it — SettingsChanged
    /// drives the same live multi-target apply a normal save gets.
    /// </summary>
    public static AppSettings? BuildSwitch(AppSettings current, string name)
    {
        ArgumentNullException.ThrowIfNull(current);
        var profile = Find(current, name);
        if (profile is null) return null;
        var next = CaptureSnapshot(profile.Settings);
        next.SettingsProfiles = Clone(current).SettingsProfiles ?? [];
        next.ActiveSettingsProfileName = profile.Name.Trim();
        return next;
    }
}
