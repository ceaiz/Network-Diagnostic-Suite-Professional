using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using NetworkDiagnostic.Core.Utils;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Checks GitHub Releases for a newer published version of the app and, on explicit request,
/// downloads and verifies the update installer. Updates are never downloaded or launched
/// silently: <see cref="DownloadAndVerifyAsync"/> runs only when the user asks for the update,
/// and <see cref="LaunchInstaller"/> runs only from a separate, explicit user action after a
/// successful, checksum-verified download.
/// </summary>
public sealed class UpdateService : IDisposable
{
    public const string RepoUrl = "https://github.com/ceaiz/NetworkDiagnosticSuiteProfessional";
    private const string ReleasesApi = "https://api.github.com/repos/ceaiz/NetworkDiagnosticSuiteProfessional/releases/latest";

    private readonly HttpClient _http;

    // v2.4.0 (Phase 0, CA1001): owns its HttpClient. DI singleton — the
    // container disposes it at shutdown.
    public void Dispose() => _http.Dispose();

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
            var releaseNotes = root.TryGetProperty("body", out var b) ? b.GetString() : null;
            if (tag is null) return new UpdateCheckResult(false, null, RepoUrl, "The latest release has no tag.");
            var (installerName, installerUrl, checksumUrl) = UpdateInstaller.SelectInstallerAssets(root);
            if (VersionTag.IsNewer(tag, Version.Parse(CurrentVersion)))
                return new UpdateCheckResult(true, tag, url ?? RepoUrl, $"Version {tag} is available (you have v{CurrentVersion}).",
                    installerName, installerUrl, checksumUrl, releaseNotes);
            return new UpdateCheckResult(false, tag, url ?? RepoUrl, $"You are running the latest version (v{CurrentVersion}).",
                installerName, installerUrl, checksumUrl, releaseNotes);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException
            or InvalidOperationException or FormatException or TimeoutException)
        {
            return new UpdateCheckResult(false, null, RepoUrl, "Update check failed (offline or rate limited): " + ex.Message);
        }
    }

    /// <summary>
    /// Downloads the installer for a previously reported update into
    /// <c>%TEMP%/NetworkDiagnosticSuiteProfessional/update/</c>, downloads its <c>.sha256</c>
    /// checksum, and verifies the installer against it. The unverified installer is deleted on
    /// any failure — including a checksum mismatch — so a corrupt or tampered file can never be
    /// launched. This method is only ever called in response to an explicit user action; it
    /// never runs silently and it never launches the installer itself.
    /// <paramref name="progress"/> reports the installer download as a fraction from 0 to 1
    /// when the server provides a content length.
    /// </summary>
    public async Task<UpdateDownloadResult> DownloadAndVerifyAsync(
        UpdateCheckResult check, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(check);
        string? installerPath = null;
        try
        {
            var installerName = check.InstallerName;
            var installerUrl = check.InstallerUrl;
            var checksumUrl = check.ChecksumUrl;

            // Checks made before asset URLs were recorded carry no URLs: re-fetch the release.
            if (installerUrl is null || checksumUrl is null)
            {
                var fetched = await FetchLatestReleaseAssetsAsync(ct);
                installerName ??= fetched.InstallerName;
                installerUrl ??= fetched.InstallerUrl;
                checksumUrl ??= fetched.ChecksumUrl;
            }

            if (installerUrl is null)
                return new UpdateDownloadResult(false, null,
                    "The latest release does not publish an installer asset to download.");
            if (checksumUrl is null)
                return new UpdateDownloadResult(false, null,
                    "The latest release does not publish a .sha256 checksum, so the installer cannot be verified. Download cancelled.");

            var fileName = Path.GetFileName(
                string.IsNullOrWhiteSpace(installerName) ? new Uri(installerUrl).LocalPath : installerName);
            if (string.IsNullOrWhiteSpace(fileName))
                return new UpdateDownloadResult(false, null, "The installer asset has no usable file name.");

            var updateDir = Path.Combine(
                Path.GetTempPath(), "NetworkDiagnosticSuiteProfessional", "update");
            Directory.CreateDirectory(updateDir);
            installerPath = Path.Combine(updateDir, fileName);

            // The shared client times out after 10 s, which suits API checks but not a
            // ~90 MB installer: downloads get their own client bounded only by the token.
            using var downloadHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

            await DownloadFileAsync(downloadHttp, installerUrl, installerPath, progress, ct);

            var checksumContent = await downloadHttp.GetStringAsync(checksumUrl, ct);
            var expectedHash = UpdateInstaller.ParseSha256File(checksumContent);
            if (expectedHash is null)
            {
                TryDelete(installerPath);
                return new UpdateDownloadResult(false, null,
                    "The downloaded .sha256 file did not contain a valid SHA-256 hash. The installer was deleted.");
            }

            if (!await UpdateInstaller.VerifyFileHashAsync(installerPath, expectedHash, ct))
            {
                TryDelete(installerPath);
                return new UpdateDownloadResult(false, null,
                    "Checksum verification failed: the downloaded installer does not match its published SHA-256. The installer was deleted.");
            }

            progress?.Report(1.0);
            var tagSuffix = check.LatestTag is null ? "" : $" {check.LatestTag}";
            return new UpdateDownloadResult(true, installerPath,
                $"Update{tagSuffix} downloaded and verified against its published SHA-256 checksum.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (installerPath is not null) TryDelete(installerPath);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException
            or FormatException or TimeoutException or UriFormatException or UnauthorizedAccessException)
        {
            if (installerPath is not null) TryDelete(installerPath);
            return new UpdateDownloadResult(false, null, "Update download failed: " + ex.Message);
        }
    }

    /// <summary>
    /// Launches a previously downloaded and verified installer. This is only ever called from
    /// an explicit user action (for example, the user pressing an "Install update" button after
    /// a verified download) — updates are never launched silently or automatically.
    /// Returns false when the file is missing or the launch fails.
    /// </summary>
    public static bool LaunchInstaller(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
            or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Re-fetches the latest-release JSON and selects its installer/checksum assets.</summary>
    private async Task<(string? InstallerName, string? InstallerUrl, string? ChecksumUrl)>
        FetchLatestReleaseAssetsAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesApi);
        request.Headers.UserAgent.ParseAdd($"NetworkDiagnosticSuiteProfessional/{CurrentVersion} (release check)");
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return UpdateInstaller.SelectInstallerAssets(doc.RootElement);
    }

    /// <summary>Streams a URL to a local file, reporting downloaded fraction (0 to 1) when the length is known.</summary>
    private static async Task DownloadFileAsync(
        HttpClient http, string url, string destination, IProgress<double>? progress, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd($"NetworkDiagnosticSuiteProfessional/{CurrentVersion} (update download)");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(ct);
        await using var target = new FileStream(
            destination, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 81920, useAsync: true);
        var buffer = new byte[81920];
        long downloaded = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
            downloaded += read;
            if (total is > 0) progress?.Report((double)downloaded / total.Value);
        }
    }

    /// <summary>Best-effort removal of a partial or unverified installer; never throws.</summary>
    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public sealed record UpdateCheckResult(
    bool HasUpdate, string? LatestTag, string ReleaseUrl, string Message,
    string? InstallerName = null, string? InstallerUrl = null, string? ChecksumUrl = null,
    string? ReleaseNotes = null);

/// <summary>Outcome of <see cref="UpdateService.DownloadAndVerifyAsync"/>; <c>InstallerPath</c> is set only on a verified success.</summary>
public sealed record UpdateDownloadResult(bool Success, string? InstallerPath, string Message);
