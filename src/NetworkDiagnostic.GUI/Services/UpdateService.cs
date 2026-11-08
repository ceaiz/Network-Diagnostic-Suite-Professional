using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Serialization;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Utils;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>Result of a single update check against GitHub Releases.</summary>
public sealed record UpdateCheckResult(
    bool HasUpdate, string CurrentVersion, string? LatestVersion, string? ReleaseUrl,
    string? ReleaseName, string? Notes, DateTimeOffset? PublishedAt, string? Error, bool Checked)
{
    public string StatusText => !Checked
        ? $"Check failed: {Error}"
        : HasUpdate
            ? $"Version {LatestVersion} is available (installed: {CurrentVersion})."
            : $"You are up to date (installed: {CurrentVersion}).";
}

/// <summary>
/// Checks GitHub Releases for a newer version. Uses the public REST API without authentication
/// (60 requests/hour is far more than the app needs). Version comparison is based on the
/// numeric triple inside the tag (v1.3.0 → 1.3.0); anything unparseable counts as "newer".
/// </summary>
public sealed class UpdateService
{
    private const string DefaultRepo = "amir/NetworkDiagnosticSuiteProfessional"; // change in Settings

    private readonly ISettingsService _settings;
    private readonly HttpClient _http;

    public UpdateService(ISettingsService settings, HttpClient? http = null)
    {
        _settings = settings;
        _http = http ?? new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(8);
        if (!_http.DefaultRequestHeaders.Contains("User-Agent"))
            _http.DefaultRequestHeaders.Add("User-Agent", "NetworkDiagnosticSuiteProfessional");
        if (!_http.DefaultRequestHeaders.Contains("Accept"))
            _http.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
    }

    public static string CurrentVersion
    {
        get
        {
            try { return Assembly.GetEntryAssembly()!.GetName().Version!.ToString(3); }
            catch { return "0.0.0"; }
        }
    }

    public string Repository
    {
        get
        {
            var configured = _settings.Current.UpdateRepository;
            return string.IsNullOrWhiteSpace(configured) ? DefaultRepo : configured.Trim();
        }
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        var current = CurrentVersion;
        try
        {
            var url = $"https://api.github.com/repos/{Repository}/releases/latest";
            using var response = await _http.GetAsync(url, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return new UpdateCheckResult(false, current, null, null, null, null, null,
                    $"No releases found at github.com/{Repository}. Set your repository in Settings.", Checked: false);
            response.EnsureSuccessStatusCode();
            var release = await response.Content.ReadFromJsonAsync<GitHubRelease>(cancellationToken: ct);
            if (release?.TagName is null)
                return new UpdateCheckResult(false, current, null, null, null, null, null, "Release response was empty.", Checked: false);

            var latest = VersionTag.Parse(release.TagName);
            var hasUpdate = latest is null ? true : Version.Parse(latest) > Version.Parse(current);
            return new UpdateCheckResult(hasUpdate, current, latest, release.HtmlUrl, release.Name,
                release.Body, release.PublishedAt, null, Checked: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return new UpdateCheckResult(false, current, null, null, null, null, null,
                ex is TaskCanceledException ? "Update check timed out (8 s)." : ex.Message, Checked: false);
        }
    }

    public static void OpenReleasePage(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { /* browser launch is best-effort */ }
    }

    internal static string? ParseVersion(string tag) => VersionTag.Parse(tag);

    private sealed record GitHubRelease(
        [property: JsonPropertyName("tag_name")] string? TagName,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("html_url")] string? HtmlUrl,
        [property: JsonPropertyName("body")] string? Body,
        [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt);
}
