using System.IO;
using System.Text.Json;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Validation;
using Microsoft.Extensions.Logging;

namespace NetworkDiagnostic.Infrastructure.Settings;

/// <summary>
/// JSON settings persisted under %AppData%/NetworkDiagnosticSuiteProfessional.
/// Validation runs before every save; saves are atomic (write to a temp file, then
/// <see cref="File.Replace"/>/<see cref="File.Move"/>), and unreadable or corrupt files
/// fall back to defaults instead of crashing the app.
/// </summary>
public sealed class JsonSettingsService : ISettingsService
{
    private readonly string _path;
    private readonly string _directory;
    private readonly object _sync = new();
    private AppSettings _current;
    private readonly ILogger<JsonSettingsService>? _logger;

    public JsonSettingsService(string? directoryOverride = null, ILogger<JsonSettingsService>? logger = null)
    {
        _directory = directoryOverride
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetworkDiagnosticSuiteProfessional");
        Directory.CreateDirectory(_directory);
        _path = Path.Combine(_directory, AppSettings.FileName);
        _logger = logger;
        _current = Load();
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
                if (loaded is not null) return loaded;
            }
        }
        catch (JsonException)
        {
            // Corrupt settings fall back to defaults; the broken file is preserved for inspection.
            PreserveBrokenFile();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable file (locked, denied, disk issues): defaults, never a startup crash.
            _logger?.LogWarning(ex, "Settings file could not be read — falling back to defaults.");
        }
        return new AppSettings();
    }

    private void PreserveBrokenFile()
    {
        try { File.Copy(_path, _path + ".corrupt", overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "Corrupt settings file could not be preserved.");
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

    private void AtomicWrite(AppSettings settings)
    {
        var temp = Path.Combine(_directory, $"{AppSettings.FileName}.tmp");
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, AppSettings.JsonOptions));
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
            File.WriteAllText(_path, JsonSerializer.Serialize(settings, AppSettings.JsonOptions));
            try { File.Delete(temp); } catch (IOException) { }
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
