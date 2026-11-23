using System.Globalization;
using System.IO.Compression;
using System.Net;

namespace NetworkDiagnostic.Network;

/// <summary>
/// Downloads the DB-IP free lite databases (CC BY 4.0) at runtime, because
/// the .mmdb binaries cannot ship in the repo or the snapshot. This fetches
/// a static database file only — no user traffic data is ever sent.
/// Behaviour: when both files already exist in the target directory and are
/// younger than 35 days, it returns true without any network access.
/// Otherwise it downloads the current UTC month's files from
/// download.db-ip.com, stepping back up to 3 months on 404, gunzips each to
/// a temp file in the same directory and atomically replaces the target.
/// Never throws; failure returns false and sets <see cref="LastError"/>.
/// </summary>
public sealed class GeoIpDatabaseUpdater
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromMinutes(5) };

    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _clock;

    /// <summary>Creates an updater; an injected client/clock is mainly for tests.</summary>
    public GeoIpDatabaseUpdater(HttpClient? httpClient = null, Func<DateTimeOffset>? clock = null)
    {
        _http = httpClient ?? SharedHttp;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Why the last <see cref="EnsureDatabasesAsync"/> call failed, or null on success.</summary>
    public string? LastError { get; private set; }

    /// <summary>Ensures fresh country + ASN databases exist in <paramref name="directory"/>.</summary>
    public async Task<bool> EnsureDatabasesAsync(string directory, CancellationToken ct = default)
    {
        LastError = null;
        if (string.IsNullOrWhiteSpace(directory))
        {
            LastError = "database directory is null or empty";
            return false;
        }

        try
        {
            Directory.CreateDirectory(directory);
            var countryPath = Path.Combine(directory, LocalGeoIpDatabase.CountryFileName);
            var asnPath = Path.Combine(directory, LocalGeoIpDatabase.AsnFileName);

            if (IsFresh(countryPath) && IsFresh(asnPath)) return true;

            if (!IsFresh(countryPath) && !await DownloadOneAsync("country", countryPath, ct).ConfigureAwait(false))
            {
                return false;
            }
            if (!IsFresh(asnPath) && !await DownloadOneAsync("asn", asnPath, ct).ConfigureAwait(false))
            {
                return false;
            }
            return File.Exists(countryPath) && File.Exists(asnPath);
        }
        catch (Exception ex)
        {
            LastError = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private bool IsFresh(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var age = _clock() - new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
            return age >= TimeSpan.Zero && age < TimeSpan.FromDays(35);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task<bool> DownloadOneAsync(string kind, string destinationPath, CancellationToken ct)
    {
        var now = _clock().UtcDateTime;
        for (var back = 0; back <= 3; back++)
        {
            var month = now.AddMonths(-back);
            var stamp = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var url = $"https://download.db-ip.com/free/dbip-{kind}-lite-{stamp}.mmdb.gz";
            try
            {
                using var response = await _http.GetAsync(new Uri(url), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound) continue; // step back a month
                if (!response.IsSuccessStatusCode)
                {
                    LastError = $"download of {url} failed with HTTP {(int)response.StatusCode}";
                    return false;
                }

                var directory = Path.GetDirectoryName(destinationPath)!;
                var tempPath = Path.Combine(directory, $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.tmp");
                try
                {
                    await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                    await using (var gzip = new GZipStream(source, CompressionMode.Decompress))
                    await using (var file = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        await gzip.CopyToAsync(file, ct).ConfigureAwait(false);
                    }
                    File.Move(tempPath, destinationPath, overwrite: true);
                    return true;
                }
                finally
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                    catch (Exception) { /* best-effort temp cleanup */ }
                }
            }
            catch (OperationCanceledException)
            {
                LastError = "download cancelled";
                return false;
            }
            catch (Exception ex)
            {
                LastError = $"{ex.GetType().Name}: {ex.Message}";
                return false;
            }
        }

        LastError = $"no dbip-{kind}-lite database found for the current month or the 3 previous months";
        return false;
    }
}
