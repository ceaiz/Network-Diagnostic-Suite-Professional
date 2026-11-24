using System.Diagnostics;
using NetworkDiagnostic.Core.Options;

namespace NetworkDiagnostic.Network;

/// <summary>Result of one bufferbloat measurement (v2.1.0).</summary>
/// <param name="TimestampUtc">When the measurement started.</param>
/// <param name="IdleLatencyMs">Median latency with no load; 0 when every idle probe failed.</param>
/// <param name="LoadedDownloadLatencyMs">Median latency while the download leg saturated the link; 0 when unavailable.</param>
/// <param name="LoadedUploadLatencyMs">Median latency while the upload leg saturated the link; 0 when unavailable.</param>
/// <param name="Grade">Letter grade from the worst added latency (see <see cref="BufferbloatGrader"/>); "N/A" when it cannot be graded.</param>
/// <param name="ServerUrl">The endpoint the measurement ran against.</param>
/// <param name="Error">Combined per-leg error text, or null when every leg succeeded.</param>
public sealed record BufferbloatResult(
    DateTimeOffset TimestampUtc,
    double IdleLatencyMs,
    double LoadedDownloadLatencyMs,
    double LoadedUploadLatencyMs,
    string Grade,
    string ServerUrl,
    string? Error);

/// <summary>
/// Pure bufferbloat grading (v2.1.0). The grade is driven by the *added*
/// latency under load (loaded − idle), following the widely used DSLReports
/// bands: a well-managed queue (AQM) keeps added latency in single digits.
/// </summary>
public static class BufferbloatGrader
{
    /// <summary>Grades an added-latency figure in milliseconds.</summary>
    public static string Grade(double addedLatencyMs) => addedLatencyMs switch
    {
        <= 5 => "A+",
        <= 30 => "A",
        <= 60 => "B",
        <= 200 => "C",
        <= 400 => "D",
        _ => "F"
    };

    /// <summary>
    /// Grades a full measurement: the added latency is the worst loaded leg
    /// minus idle. Returns "N/A" when idle or both loaded figures are missing
    /// (0 is the "unavailable" sentinel used by <see cref="BufferbloatResult"/>).
    /// </summary>
    public static string GradeFor(double idleMs, double loadedDownloadMs, double loadedUploadMs)
    {
        if (idleMs <= 0) return "N/A";
        var loaded = Math.Max(loadedDownloadMs, loadedUploadMs);
        if (loaded <= 0) return "N/A";
        return Grade(Math.Max(0, loaded - idleMs));
    }

    /// <summary>Median of the successful samples, or 0 when there are none.</summary>
    public static double MedianOrZero(IEnumerable<double> samples)
    {
        var sorted = samples.Where(s => s > 0).OrderBy(s => s).ToList();
        if (sorted.Count == 0) return 0;
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }
}

/// <summary>
/// Bufferbloat test (v2.1.0): measures latency idle, then again while a
/// download and then an upload saturate the link, and grades the increase.
/// It deliberately reuses the existing speed-test endpoints from
/// <see cref="SpeedTestSettings"/> (Cloudflare's <c>speed.cloudflare.com</c>
/// by default) — the same disclosure as the speed test applies: results say
/// as much about the endpoint and path as about the access link. Every leg
/// is fault-isolated: a failing leg zeroes its own figure and contributes
/// to <see cref="BufferbloatResult.Error"/> instead of throwing.
/// </summary>
public sealed class BufferbloatService : IDisposable
{
    private static readonly TimeSpan LoadPhase = TimeSpan.FromSeconds(4);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public BufferbloatService() : this(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, ownsHttp: true) { }

    /// <summary>Creates a service with an injectable HTTP client (used by tests).</summary>
    public BufferbloatService(HttpClient httpClient) : this(httpClient, ownsHttp: false) { }

    private BufferbloatService(HttpClient httpClient, bool ownsHttp)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _ownsHttp = ownsHttp;
    }

    public async Task<BufferbloatResult> MeasureAsync(SpeedTestSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var started = DateTimeOffset.UtcNow;
        var errors = new List<string>();
        var downloadUrl = string.IsNullOrWhiteSpace(settings.DownloadUrl)
            ? "https://speed.cloudflare.com/__down" : settings.DownloadUrl.Trim();
        var uploadUrl = string.IsNullOrWhiteSpace(settings.UploadUrl)
            ? "https://speed.cloudflare.com/__up" : settings.UploadUrl.Trim();

        // 1) Idle latency: five small probes, median wins.
        var idleSamples = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            if (await ProbeLatencyAsync(downloadUrl, ct) is { } ms) idleSamples.Add(ms);
        }
        if (idleSamples.Count == 0) errors.Add("Idle latency probes failed.");
        var idle = BufferbloatGrader.MedianOrZero(idleSamples);

        // 2) Latency while downloading, 3) while uploading.
        var loadedDownload = await MeasureLoadedAsync(
            () => DownloadLoadAsync(downloadUrl, settings.DownloadBytes, ct),
            downloadUrl, errors, "download", ct);
        var loadedUpload = await MeasureLoadedAsync(
            () => UploadLoadAsync(uploadUrl, ct),
            downloadUrl, errors, "upload", ct);

        return new BufferbloatResult(
            started, idle, loadedDownload, loadedUpload,
            BufferbloatGrader.GradeFor(idle, loadedDownload, loadedUpload),
            downloadUrl,
            errors.Count == 0 ? null : string.Join(" ", errors));
    }

    /// <summary>Runs one load generator in the background while sampling latency.</summary>
    private async Task<double> MeasureLoadedAsync(
        Func<Task> load, string latencyUrl, List<string> errors, string leg, CancellationToken ct)
    {
        var samples = new List<double>();
        try
        {
            var loadTask = Task.Run(load, ct);
            var deadline = DateTimeOffset.UtcNow + LoadPhase;
            while (DateTimeOffset.UtcNow < deadline && !loadTask.IsCompleted && !ct.IsCancellationRequested)
            {
                if (await ProbeLatencyAsync(latencyUrl, ct) is { } ms) samples.Add(ms);
            }
            try { await loadTask; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { /* the load leg's own failure shows up as missing samples */ }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // fault isolation, as with every other leg in this service
        }
        if (samples.Count == 0) errors.Add($"Latency probes under {leg} load failed.");
        return BufferbloatGrader.MedianOrZero(samples);
    }

    /// <summary>One latency probe: a zero-byte download against the speed endpoint,
    /// timed to completion of the (empty) body.</summary>
    private async Task<double?> ProbeLatencyAsync(string downloadUrl, CancellationToken ct)
    {
        try
        {
            var watch = Stopwatch.StartNew();
            using var response = await _http.GetAsync(
                $"{downloadUrl}?bytes=0", HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            watch.Stop();
            return response.IsSuccessStatusCode ? watch.Elapsed.TotalMilliseconds : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task DownloadLoadAsync(string downloadUrl, int bytes, CancellationToken ct)
    {
        var size = Math.Clamp(bytes, 1_000_000, 200_000_000);
        using var response = await _http.GetAsync(
            $"{downloadUrl}?bytes={size}", HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[64 * 1024];
        while (await stream.ReadAsync(buffer, ct).ConfigureAwait(false) > 0)
        {
            // discard: the point is saturating the link, not the data
        }
    }

    private async Task UploadLoadAsync(string uploadUrl, CancellationToken ct)
    {
        var payload = new byte[1_000_000];
        new Random(42).NextBytes(payload);
        var deadline = DateTimeOffset.UtcNow + LoadPhase + TimeSpan.FromSeconds(2);
        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            using var content = new ByteArrayContent(payload);
            using var response = await _http.PostAsync(uploadUrl, content, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
