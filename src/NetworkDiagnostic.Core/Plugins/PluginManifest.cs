using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetworkDiagnostic.Core.Plugins;

/// <summary>
/// Manifest for one user plugin tool (v2.0.0): a single JSON file (<c>*.json</c>)
/// in the plugins folder (see <see cref="Options.PluginSettings.Folder"/>)
/// declaring an external command the app may run as a tool.
///
/// <para>Manifest schema — one JSON object per file:</para>
/// <code>
/// {
///   "id":             "my-check",          // string, REQUIRED, slug: letters, digits, '-' and '_' only, must start with a letter or digit
///   "name":           "My check",          // string, REQUIRED, display name
///   "description":    "What it does",      // string, optional, default ""
///   "command":        "powershell",        // string, REQUIRED, executable or interpreter (no shell is involved)
///   "args":           ["-File", "check.ps1", "{target}"],  // string[], optional, default []
///   "timeoutSeconds": 60,                  // int, optional, default 60, clamped to 1–600 at parse time
///   "enabled":        false                // bool, optional, default false — a plugin never runs unless
///                                          // its manifest explicitly enables it AND the master switch
///                                          // (AppSettings.Plugins.Enabled) is also on
/// }
/// </code>
/// <para>The literal placeholder <c>{target}</c> may appear anywhere inside any
/// <c>args</c> entry; at run time it is substituted with the tool target the user
/// supplied (or an empty string when no target was given).</para>
///
/// <para>Parsing is total: <see cref="TryParse"/> never throws. Broken JSON and
/// manifests failing <see cref="Validate"/> come back as <c>false</c> plus a list
/// of human-readable error strings, so discovery can skip the file and record why
/// instead of crashing. The only silent repair is the documented
/// <c>timeoutSeconds</c> clamp, applied by <see cref="Normalize"/>.</para>
///
/// <para>Plugin output mirrors the built-in tools: the GUI tools page renders a
/// tool run as plain text lines (stdout lines, then stderr, then an
/// <c>[error] …</c> line on failure), and the runner's result type carries
/// exactly that shape (StandardOutput / StandardError / Error).</para>
/// </summary>
public sealed class PluginManifest
{
    /// <summary>Timeout applied when a manifest omits <c>timeoutSeconds</c>.</summary>
    public const int DefaultTimeoutSeconds = 60;

    /// <summary>Smallest honoured timeout; smaller values are clamped up to this.</summary>
    public const int MinTimeoutSeconds = 1;

    /// <summary>Largest honoured timeout; larger values are clamped down to this.</summary>
    public const int MaxTimeoutSeconds = 600;

    /// <summary>Placeholder substituted with the run target inside <see cref="Args"/> entries.</summary>
    public const string TargetPlaceholder = "{target}";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    /// <summary>Stable plugin identifier (slug). Required.</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>Display name shown next to the built-in tools. Required.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional one-line description; empty when the manifest omits it.</summary>
    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    /// <summary>Executable or interpreter to launch (e.g. "powershell", "python"). Required.
    /// Started directly without a shell by the runner.</summary>
    [JsonPropertyName("command")]
    public string Command { get; set; } = string.Empty;

    /// <summary>Arguments passed to <see cref="Command"/>, one entry per argument
    /// (no quoting needed). Entries may contain <see cref="TargetPlaceholder"/>.</summary>
    [JsonPropertyName("args")]
    public List<string> Args { get; set; } = [];

    /// <summary>Per-run timeout in seconds. Default <see cref="DefaultTimeoutSeconds"/>;
    /// clamped to <see cref="MinTimeoutSeconds"/>–<see cref="MaxTimeoutSeconds"/> by
    /// <see cref="Normalize"/> (out-of-range values are clamped, never a validation error).</summary>
    [JsonPropertyName("timeoutSeconds")]
    public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;

    /// <summary>Per-plugin opt-in. Defaults to <c>false</c>: a plugin never runs unless
    /// its manifest explicitly sets this to <c>true</c> — and even then the master
    /// switch (<see cref="Options.PluginSettings.Enabled"/>) must also be on.</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = false;

    /// <summary>
    /// Trims the string fields, replaces a null <see cref="Args"/> list (and any null
    /// entries, which JSON can smuggle in) and clamps <see cref="TimeoutSeconds"/>
    /// into <see cref="MinTimeoutSeconds"/>–<see cref="MaxTimeoutSeconds"/>.
    /// Idempotent; called by <see cref="TryParse"/> before validation.
    /// </summary>
    public void Normalize()
    {
        Id = (Id ?? string.Empty).Trim();
        Name = (Name ?? string.Empty).Trim();
        Description = (Description ?? string.Empty).Trim();
        Command = (Command ?? string.Empty).Trim();
        Args = Args is null ? [] : Args.Select(a => a ?? string.Empty).ToList();
        TimeoutSeconds = Math.Clamp(TimeoutSeconds, MinTimeoutSeconds, MaxTimeoutSeconds);
    }

    /// <summary>
    /// Validates the (normalized) manifest and returns one clear error string per
    /// problem; an empty list means the manifest is runnable. Checks: <c>id</c>
    /// present and a valid slug, <c>name</c> present, <c>command</c> present.
    /// <c>timeoutSeconds</c> is deliberately not an error — it is clamped instead.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Id))
            errors.Add("Plugin manifest is missing required field 'id'.");
        else if (!IsValidSlug(Id.Trim()))
            errors.Add($"Plugin id '{Id.Trim()}' is not a valid slug (use letters, digits, '-' and '_' only, starting with a letter or digit).");
        if (string.IsNullOrWhiteSpace(Name))
            errors.Add("Plugin manifest is missing required field 'name'.");
        if (string.IsNullOrWhiteSpace(Command))
            errors.Add("Plugin manifest is missing required field 'command'.");
        return errors;
    }

    /// <summary>True when <paramref name="value"/> is a slug: letters, digits,
    /// '-' and '_', starting with a letter or digit.</summary>
    public static bool IsValidSlug(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        if (!char.IsLetterOrDigit(value[0])) return false;
        foreach (var c in value)
            if (!char.IsLetterOrDigit(c) && c is not '-' and not '_') return false;
        return true;
    }

    /// <summary>
    /// Parses and validates a manifest from its JSON text. Never throws: malformed
    /// JSON, a non-object root, wrong field types and validation failures all return
    /// <c>false</c> with the reasons in <paramref name="errors"/>. On a validation
    /// failure <paramref name="manifest"/> still carries the parsed (normalized)
    /// value so callers can inspect what was in the file; on a JSON failure it is null.
    /// </summary>
    public static bool TryParse(string? json, out PluginManifest? manifest, out IReadOnlyList<string> errors)
    {
        manifest = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            errors = ["Plugin manifest is empty."];
            return false;
        }
        PluginManifest? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<PluginManifest>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            errors = [$"Plugin manifest is not valid JSON: {ex.Message}"];
            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            errors = [$"Plugin manifest could not be parsed: {ex.Message}"];
            return false;
        }
        if (parsed is null)
        {
            errors = ["Plugin manifest is empty (JSON 'null')."];
            return false;
        }
        parsed.Normalize();
        manifest = parsed;
        errors = parsed.Validate();
        return errors.Count == 0;
    }
}
