using System.Diagnostics;
using System.Net;
using System.Text.Json;
using NetworkDiagnostic.Core.Options;

namespace NetworkDiagnostic.Network;

/// <summary>Result of one built-in speed-test measurement (v2.0.0).</summary>
/// <param name="TimestampUtc">When the measurement started.</param>
/// <param name="DownloadMbps">Measured download throughput in megabits per second; 0 when that leg failed.</param>
/// <param name="UploadMbps">Measured upload throughput in megabits per second; 0 when that leg failed.</param>
/// <param name="LatencyMs">Best (minimum) of three header round-trips in milliseconds; 0 when all failed.</param>
/// <param name="ServerUrl">The download (server) URL the measurement ran against.</param>
/// <param name="Error">Combined per-leg error text, or null when every leg succeeded.</param>
public sealed record SpeedTestResult(
    DateTimeOffset TimestampUtc,
    double DownloadMbps,
    double UploadMbps,
    double LatencyMs,
    string ServerUrl,
    string? Error);

/// <summary>
/// Built-in internet speed test (v2.0.0) against the endpoints in
/// <see cref="SpeedTestSettings"/> (Cloudflare's public endpoints by default):
/// latency is the minimum of three header round-trips, download streams the
/// <c>__down?bytes=…</c> body counting bytes against a stopwatch, and upload
/// POSTs a generated payload to <c>__up</c>. A failing leg zeroes its own
/// figure and contributes to <see cref="SpeedTestResult.Error"/> instead of
/// throwing, so a half-working connection still yields a usable result.
/// Results are kept in an in-memory, newest-first history (capped at
/// <see cref="MaxHistoryEntries"/>) optionally persisted to a JSON file.
/// Scheduling is handled elsewhere; this service only exposes measurement.
/// </summary>
public sealed class SpeedTestService : IDisposable
{
    /// <summary>Maximum number of results kept in the history.</summary>
    public const int MaxHistoryEntries = 500;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string? _historyFilePath;
    private readonly object _sync = new();
    private readonly List<SpeedTestResult> _history = [];

    /// <summary>Creates a service with its own HTTP client and no persisted history.</summary>
    public SpeedTestService()
        : this(new HttpClient { Timeout = TimeSpan.FromSeconds(120) }, null, ownsHttp: true)
    {
    }

    /// <summary>Creates a service with an injectable HTTP client (used by tests) and no persisted history.</summary>
    public SpeedTestService(HttpClient httpClient)
        : this(httpClient, null, ownsHttp: false)
    {
    }

    /// <summary>Creates a service whose history is persisted to <paramref name="historyFilePath"/>.</summary>
    public SpeedTestService(string? historyFilePath)
        : this(new HttpClient { Timeout = TimeSpan.FromSeconds(120) }, historyFilePath, ownsHttp: true)
    {
    }

    /// <summary>Creates a service with an injectable HTTP client and a persisted history file.</summary>
    public SpeedTestService(HttpClient httpClient, string? historyFilePath)
        : this(httpClient, historyFilePath, ownsHttp: false)
    {
    }

    private SpeedTestService(HttpClient httpClient, string? historyFilePath, bool ownsHttp)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _ownsHttp = ownsHttp;
        _historyFilePath = string.IsNullOrWhiteSpace(historyFilePath) ? null : historyFilePath;
        if (_historyFilePath is not null)
            Load();
    }

    /// <summary>Disposes the HTTP client only when this service created it itself.</summary>
    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }

    /// <summary>Path of the JSON history file, or null for an in-memory-only history.</summary>
    public string? HistoryFilePath => _historyFilePath;

    /// <summary>The in-memory history, newest first, capped at <see cref="MaxHistoryEntries"/>.</summary>
    public IReadOnlyList<SpeedTestResult> History
    {
        get { lock (_sync) return [.. _history]; }
    }

    // ---- Pure helpers ----

    /// <summary>
    /// Converts a byte count and an elapsed time to megabits per second.
    /// A non-positive byte count or elapsed time yields 0 rather than a
    /// divide-by-zero or an infinite speed.
    /// </summary>
    public static double ComputeMbps(long bytes, TimeSpan elapsed)
    {
        if (bytes <= 0 || elapsed <= TimeSpan.Zero)
            return 0;
        return bytes * 8d / elapsed.TotalSeconds / 1_000_000d;
    }

    /// <summary>Overload of <see cref="ComputeMbps(long, TimeSpan)"/> taking elapsed seconds.</summary>
    public static double ComputeMbps(long bytes, double elapsedSeconds) =>
        elapsedSeconds <= 0 ? 0 : ComputeMbps(bytes, TimeSpan.FromSeconds(elapsedSeconds));

    /// <summary>
    /// Builds the Cloudflare-style download URI: appends <c>bytes=&lt;n&gt;</c>
    /// to <paramref name="baseUrl"/> with <c>?</c> or <c>&amp;</c> as needed.
    /// The byte count is clamped to 1–200 MB.
    /// </summary>
    public static Uri BuildDownloadUri(string baseUrl, long bytes)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
            throw new ArgumentException("The download URL must be a valid absolute HTTP or HTTPS URL.", nameof(baseUrl));
        var clamped = Math.Clamp(bytes, 1L, 200_000_000L);
        var separator = string.IsNullOrEmpty(uri.Query) ? "?" : "&";
        return new Uri($"{baseUrl}{separator}bytes={clamped}", UriKind.Absolute);
    }

    /// <summary>Overload of <see cref="BuildDownloadUri(string, long)"/> for an <see cref="int"/> byte count.</summary>
    public static Uri BuildDownloadUri(string baseUrl, int bytes) => BuildDownloadUri(baseUrl, (long)bytes);

    /// <summary>Overload of <see cref="BuildDownloadUri(string, long)"/> taking a base <see cref="Uri"/>.</summary>
    public static Uri BuildDownloadUri(Uri baseUri, long bytes)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        return BuildDownloadUri(baseUri.ToString(), bytes);
    }

    // ---- History ----

    /// <summary>
    /// Adds a result at the head of the history (newest first), trims the
    /// history to <see cref="MaxHistoryEntries"/> and persists it to the
    /// JSON history file when one is configured.
    /// </summary>
    public void Add(SpeedTestResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        lock (_sync)
        {
            _history.Insert(0, result);
            if (_history.Count > MaxHistoryEntries)
                _history.RemoveRange(MaxHistoryEntries, _history.Count - MaxHistoryEntries);
            PersistLocked();
        }
    }

    /// <summary>
    /// (Re)loads the history from the JSON history file into memory and
    /// returns it, newest first. A missing or corrupt file — or no configured
    /// file — yields whatever is already in memory / an empty history
    /// rather than throwing.
    /// </summary>
    public IReadOnlyList<SpeedTestResult> Load()
    {
        lock (_sync)
        {
            if (_historyFilePath is null)
                return [.. _history];
            try
            {
                if (!File.Exists(_historyFilePath))
                {
                    _history.Clear();
                    return [];
                }
                var loaded = JsonSerializer.Deserialize<List<SpeedTestResult>>(
                    File.ReadAllText(_historyFilePath), JsonOptions) ?? [];
                _history.Clear();
                // Files are written newest-first; keep that order, just cap.
                _history.AddRange(loaded.Take(MaxHistoryEntries));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // v2.9.0 (Part C, finding 22): a TRANSIENT read failure
                // (the file momentarily locked by the other process that
                // shares it) used to clear the in-memory history — and
                // the next Add() then persisted that near-empty list
                // over the previously good file, destroying the history
                // permanently. Keep serving what is already in memory.
            }
            catch (JsonException)
            {
                // A genuinely corrupt file: preserve it for inspection
                // (same pattern as JsonSettingsService.PreserveBrokenFile)
                // and start fresh, instead of silently discarding it.
                try
                {
                    var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
                    File.Copy(_historyFilePath, _historyFilePath + $".broken-{stamp}", overwrite: false);
                }
                catch (Exception) { /* best-effort preservation */ }
                _history.Clear();
            }
            return [.. _history];
        }
    }

    private void PersistLocked()
    {
        if (_historyFilePath is null)
            return;
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(_historyFilePath));
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            var temp = _historyFilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_history, JsonOptions));
            File.Move(temp, _historyFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // History persistence is best-effort: the in-memory copy stays authoritative.
        }
    }

    // ---- Measurement ----

    /// <summary>
    /// Runs one full measurement (latency, download, upload) against the
    /// endpoints in <paramref name="settings"/>, records the result in the
    /// history and returns it. Individual leg failures are reported via
    /// <see cref="SpeedTestResult.Error"/> with that leg zeroed; this method
    /// only throws for a null settings argument or caller cancellation.
    /// </summary>
    public async Task<SpeedTestResult> MeasureAsync(SpeedTestSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var started = DateTimeOffset.UtcNow;
        var serverUrl = string.IsNullOrWhiteSpace(settings.DownloadUrl) ? string.Empty : settings.DownloadUrl.Trim();
        var errors = new List<string>();

        var latencyMs = await MeasureLatencyAsync(serverUrl, ct).ConfigureAwait(false);
        if (latencyMs <= 0)
            errors.Add("Latency measurement failed.");

        var downloadBytes = Math.Clamp((long)settings.DownloadBytes, 1L, 200_000_000L);
        var (downloadMbps, downloadError) = await MeasureDownloadAsync(serverUrl, downloadBytes, ct).ConfigureAwait(false);
        if (downloadError is not null)
            errors.Add($"Download failed: {downloadError}");

        var (uploadMbps, uploadError) = await MeasureUploadAsync(settings.UploadUrl, downloadBytes, ct).ConfigureAwait(false);
        if (uploadError is not null)
            errors.Add($"Upload failed: {uploadError}");

        var result = new SpeedTestResult(
            started,
            downloadMbps,
            uploadMbps,
            latencyMs,
            serverUrl,
            errors.Count == 0 ? null : string.Join(" ", errors));
        Add(result);
        return result;
    }

    /// <summary>Convenience overload taking the whole <see cref="AppSettings"/>.</summary>
    public Task<SpeedTestResult> MeasureAsync(AppSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return MeasureAsync(settings.SpeedTest ?? new SpeedTestSettings(), ct);
    }

    /// <summary>Measures with default speed-test settings.</summary>
    public Task<SpeedTestResult> MeasureAsync(CancellationToken ct = default) =>
        MeasureAsync(new SpeedTestSettings(), ct);

    private async Task<double> MeasureLatencyAsync(string baseUrl, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            return 0;
        Uri uri;
        try
        {
            // Only headers are timed, so request the smallest body the
            // endpoint will honour (bytes=0 on Cloudflare-style servers).
            _ = BuildDownloadUri(baseUrl, 1L); // validates the base URL
            uri = new Uri(baseUrl + (baseUrl.Contains('?') ? "&" : "?") + "bytes=0", UriKind.Absolute);
        }
        catch (Exception ex) when (ex is ArgumentException or UriFormatException)
        {
            return 0;
        }

        var best = double.MaxValue;
        for (var i = 0; i < 3; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var watch = Stopwatch.StartNew();
                using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                watch.Stop();
                response.EnsureSuccessStatusCode();
                if (watch.Elapsed.TotalMilliseconds > 0)
                    best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
            {
                // One failed round-trip does not fail the leg; the min of the rest wins.
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                // Per-request timeout: same treatment as a failed round-trip.
            }
        }
        return best == double.MaxValue ? 0 : best;
    }

    private async Task<(double Mbps, string? Error)> MeasureDownloadAsync(string baseUrl, long requestedBytes, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            return (0, "No download URL is configured.");
        Uri uri;
        try
        {
            uri = BuildDownloadUri(baseUrl, requestedBytes);
        }
        catch (ArgumentException ex)
        {
            return (0, ex.Message);
        }

        try
        {
            var watch = Stopwatch.StartNew();
            using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                total += read;
            watch.Stop();
            if (total <= 0)
                return (0, "The server returned no data.");
            return (ComputeMbps(total, watch.Elapsed), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or UriFormatException)
        {
            return (0, ex.Message);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return (0, "The download timed out.");
        }
    }

    private async Task<(double Mbps, string? Error)> MeasureUploadAsync(string? uploadUrl, long downloadBytes, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(uploadUrl) || !Uri.TryCreate(uploadUrl.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
            return (0, "No valid upload URL is configured.");

        // Upload a payload comparable to the download size, bounded so a large
        // DownloadBytes setting cannot turn the upload leg into a huge POST.
        var payloadBytes = (int)Math.Clamp(downloadBytes, 10_000L, 10_000_000L);
        try
        {
            var payload = new byte[payloadBytes];
            // Deterministic fill: incompressible-looking content is unnecessary
            // here (no compression is applied), the byte count is what matters.
            for (var i = 0; i < payload.Length; i += 4096)
                payload[i] = 0xAB;
            using var content = new ByteArrayContent(payload);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            var watch = Stopwatch.StartNew();
            using var response = await _http.PostAsync(uri, content, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            watch.Stop();
            return (ComputeMbps(payloadBytes, watch.Elapsed), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or UriFormatException)
        {
            return (0, ex.Message);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return (0, "The upload timed out.");
        }
    }
}
