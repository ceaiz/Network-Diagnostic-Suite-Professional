using System.Text.Json;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Validation;

namespace NetworkDiagnostic.Infrastructure.Settings;

/// <summary>JSON settings persisted under %AppData%/NetworkDiagnosticSuiteProfessional. Validates before saving.</summary>
public sealed class JsonSettingsService : ISettingsService
{
    private readonly string _path;
    private readonly object _sync = new();
    private AppSettings _current;

    public JsonSettingsService(string? directoryOverride = null)
    {
        var dir = directoryOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetworkDiagnosticSuiteProfessional");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, AppSettings.FileName);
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
            try { File.Copy(_path, _path + ".corrupt", overwrite: true); } catch (IOException) { }
        }
        return new AppSettings();
    }

    public (bool Valid, string Error) Save(AppSettings settings)
    {
        var validation = InputValidator.ValidateSettings(settings);
        if (!validation.Valid) return validation;
        lock (_sync)
        {
            File.WriteAllText(_path, JsonSerializer.Serialize(settings, AppSettings.JsonOptions));
            _current = settings;
        }
        SettingsChanged?.Invoke(this, settings);
        return (true, string.Empty);
    }

    public AppSettings Reset()
    {
        var defaults = new AppSettings();
        Save(defaults);
        return defaults;
    }
}
