using System.IO;
using System.Text.Json;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Validation;
using NetworkDiagnostic.Core.Services;
using Microsoft.Extensions.Logging;

namespace NetworkDiagnostic.Infrastructure.Settings;

/// <summary>
/// JSON settings persisted under %AppData%/NetworkDiagnosticSuiteProfessional.
/// Validation runs before every save; saves are atomic (write to a temp file, then
/// <see cref="File.Replace"/>/<see cref="File.Move"/>), and unreadable or corrupt files
/// fall back to defaults instead of crashing the app.
///
/// Stored credentials (SNMP community strings and v3 passwords) are never
/// written in plain text: on save they are DPAPI-protected via
/// <see cref="SecretProtection"/>, and on load they are unprotected back into
/// memory. A settings file written before v1.8.0 (plain-text secrets) is
/// migrated automatically — the constructor re-saves it in protected form
/// after a successful load.
/// </summary>
public sealed class JsonSettingsService : ISettingsService
{
    private readonly string _path;
    private readonly string _directory;
    private readonly object _sync = new();
    private AppSettings _current;
    private bool _loadedLegacySecrets;
    private readonly ILogger<JsonSettingsService>? _logger;
    private readonly AppDiagnosticsLog? _diagnostics;

    public JsonSettingsService(string? directoryOverride = null, ILogger<JsonSettingsService>? logger = null, AppDiagnosticsLog? diagnostics = null)
    {
        // v2.3.0 (Task 3): kept as a field (it previously only wired the
        // SecretProtection hook) so load failures below can be recorded too.
        _diagnostics = diagnostics;
        // v2.2.0: surface silent DPAPI unprotect failures (previously a secret
        // silently became "") into the diagnostics log / logger when provided.
        // SecretProtection.LastError is always set regardless of wiring.
        if (diagnostics is not null || logger is not null)
        {
            SecretProtection.OnError = message =>
            {
                diagnostics?.Add(DiagnosticsCategories.Service, message);
                logger?.LogWarning("{SecretError}", message);
            };
        }
        _directory = directoryOverride
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetworkDiagnosticSuiteProfessional");
        Directory.CreateDirectory(_directory);
        _path = Path.Combine(_directory, AppSettings.FileName);
        _logger = logger;
        _current = Load();
        if (_loadedLegacySecrets)
        {
            // Migrate pre-v1.8.0 plain-text credentials to DPAPI-protected form.
            // Best-effort: a failed migration must never break startup; the file
            // is rewritten on the next successful Save anyway.
            try { Save(_current); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger?.LogWarning(ex, "Settings migration to protected secrets failed; continuing with in-memory settings.");
            }
        }
    }

    public AppSettings Current { get { lock (_sync) return _current; } }
    public string SettingsFilePath => _path;

    public event EventHandler<AppSettings>? SettingsChanged;

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), AppSettings.JsonOptions);
                if (loaded is not null)
                {
                    UnprotectSecrets(loaded);
                    return loaded;
                }
            }
        }
        catch (JsonException ex)
        {
            // Corrupt settings fall back to defaults; the broken file is preserved for inspection.
            // v2.3.0 (Task 3): this used to happen with NO record anywhere —
            // the user's settings silently reverted to defaults. Record it in
            // the diagnostics log and the logger (no settings content is ever
            // included, only the failure).
            _logger?.LogWarning(ex, "Settings file was corrupt — falling back to defaults; the broken file was preserved.");
            _diagnostics?.Add(DiagnosticsCategories.Service,
                "Settings file was corrupt and could not be loaded — defaults are in use; the broken file was preserved as settings.json.corrupt.");
            PreserveBrokenFile();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable file (locked, denied, disk issues): defaults, never a startup crash.
            _logger?.LogWarning(ex, "Settings file could not be read — falling back to defaults.");
            _diagnostics?.Add(DiagnosticsCategories.Service,
                "Settings file could not be read — defaults are in use: " + ex.Message);
        }
        return new AppSettings();
    }

    private void PreserveBrokenFile()
    {
        try { File.Copy(_path, _path + ".corrupt", overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "Corrupt settings file could not be preserved.");
            _diagnostics?.Add(DiagnosticsCategories.Service,
                "Corrupt settings file could not be preserved: " + ex.Message);
        }
    }

    public (bool Valid, string Error) Save(AppSettings settings)
    {
        var validation = InputValidator.ValidateSettings(settings);
        if (!validation.Valid) return validation;
        lock (_sync)
        {
            AtomicWrite(settings);
            _current = settings;
        }
        SettingsChanged?.Invoke(this, settings);
        return (true, string.Empty);
    }

    /// <summary>Serializes a deep copy of <paramref name="settings"/> with its
    /// notification secrets protected, leaving the in-memory object untouched.</summary>
    private static string SerializeForDisk(AppSettings settings)
    {
        var clone = JsonSerializer.Deserialize<AppSettings>(
            JsonSerializer.Serialize(settings, AppSettings.JsonOptions), AppSettings.JsonOptions)
            ?? new AppSettings();
        ProtectSecrets(clone);
        return JsonSerializer.Serialize(clone, AppSettings.JsonOptions);
    }

    private static void ProtectSecrets(AppSettings settings)
    {
        ProtectSecretsCore(settings);
        // v2.7.0 (§2.5): settings-profile snapshots are full AppSettings
        // copies — their credentials get exactly the same at-rest
        // protection as the live settings, never plaintext.
        foreach (var profile in settings.SettingsProfiles ?? [])
            if (profile?.Settings is not null) ProtectSecretsCore(profile.Settings);
    }

    private static void ProtectSecretsCore(AppSettings settings)
    {
        // v2.0.0: SNMP community strings are credentials.
        // v2.1.0: SNMP v3 auth/privacy passwords get the same protection.
        foreach (var device in settings.SnmpDevices)
        {
            device.Community = SecretProtection.Protect(device.Community);
            device.AuthPassword = SecretProtection.Protect(device.AuthPassword);
            device.PrivPassword = SecretProtection.Protect(device.PrivPassword);
        }
    }

    private void UnprotectSecrets(AppSettings settings)
    {
        UnprotectSecretsCore(settings);
        // v2.7.0 (§2.5): mirror of ProtectSecrets for profile snapshots.
        foreach (var profile in settings.SettingsProfiles ?? [])
            if (profile?.Settings is not null) UnprotectSecretsCore(profile.Settings);
    }

    private void UnprotectSecretsCore(AppSettings settings)
    {
        foreach (var device in settings.SnmpDevices)
        {
            if (SecretProtection.IsLegacyPlaintext(device.Community)
                || SecretProtection.IsLegacyPlaintext(device.AuthPassword)
                || SecretProtection.IsLegacyPlaintext(device.PrivPassword)) _loadedLegacySecrets = true;
            device.Community = SecretProtection.Unprotect(device.Community);
            device.AuthPassword = SecretProtection.Unprotect(device.AuthPassword);
            device.PrivPassword = SecretProtection.Unprotect(device.PrivPassword);
        }
    }

    private void AtomicWrite(AppSettings settings)
    {
        var json = SerializeForDisk(settings);
        // v2.5 audit fix: the temp name was fixed ("settings.json.tmp"), but
        // the GUI and the Windows Service intentionally share one settings
        // file — concurrent saves from the two processes collided on the
        // shared temp path and one writer got an IOException. A unique temp
        // name per save keeps the atomic replace without the collision.
        var temp = Path.Combine(_directory,
            $"{AppSettings.FileName}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temp, json);
        try
        {
            if (File.Exists(_path))
                File.Replace(temp, _path, destinationBackupFileName: null);
            else
                File.Move(temp, _path);
        }
        catch (PlatformNotSupportedException)
        {
            // Some file systems do not support File.Replace — fall back to a plain overwrite.
            File.WriteAllText(_path, json);
        }
        finally
        {
            // v2.9.0 (Part C, finding 21): a FAILED replace/move (locked
            // destination, AV interference — exactly the shared-settings
            // scenario the unique name was added for) used to leak the
            // uniquely-named temp file on every failed save. Clean it up
            // whenever it still exists; after a successful replace/move
            // it no longer does, so this is a no-op on the happy path.
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public AppSettings Reset()
    {
        var defaults = new AppSettings();
        var validation = InputValidator.ValidateSettings(defaults);
        if (validation.Valid)
            Save(defaults);
        return defaults;
    }
}
