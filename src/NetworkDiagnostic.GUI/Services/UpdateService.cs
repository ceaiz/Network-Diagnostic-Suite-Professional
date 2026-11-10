using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using NetworkDiagnostic.Core.Utils;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Checks GitHub Releases for a newer published version of the app.
/// Read-only: it never downloads or installs anything by itself — it only reports.
/// </summary>
public sealed class UpdateService
{
    public const string RepoUrl = "https://github.com/ceaiz/NetworkDiagnosticSuiteProfessional";
    private const string ReleasesApi = "https://api.github.com/repos/ceaiz/NetworkDiagnosticSuiteProfessional/releases/latest";

    private readonly HttpClient _http;

    public UpdateService() =>
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

    public static string CurrentVersion =>
        Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>Latest release tag when newer than the running version; "up to date" result otherwise.</summary>
    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesApi);
            request.Headers.UserAgent.ParseAdd($"NetworkDiagnosticSuiteProfessional/{CurrentVersion} (release check)");
            using var response = await _http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            var url = root.TryGetProperty("html_url", out var u) ? u.GetString() : RepoUrl;
            var name = root.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (tag is null) return new UpdateCheckResult(false, null, RepoUrl, "The latest release has no tag.");
            if (VersionTag.IsNewer(tag, Version.Parse(CurrentVersion)))
                return new UpdateCheckResult(true, tag, url ?? RepoUrl, $"Version {tag} is available (you have v{CurrentVersion}).");
            return new UpdateCheckResult(false, tag, url ?? RepoUrl, $"You are running the latest version (v{CurrentVersion}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException
            or InvalidOperationException or FormatException or TimeoutException)
        {
            return new UpdateCheckResult(false, null, RepoUrl, "Update check failed (offline or rate limited): " + ex.Message);
        }
    }
}

public sealed record UpdateCheckResult(bool HasUpdate, string? LatestTag, string ReleaseUrl, string Message);
