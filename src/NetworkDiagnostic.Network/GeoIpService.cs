using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace NetworkDiagnostic.Network;

/// <summary>Geolocation information for one IP address, as returned by the ip-api.com endpoint.</summary>
public sealed record GeoIpInfo(
    string Query, bool Success, string? Country, string? CountryCode, string? RegionName, string? City,
    string? Isp, string? Organization, string? AsNumber, string? Timezone,
    double? Latitude, double? Longitude, string? Error)
{
    public string Summary => Success
        ? $"{City ?? RegionName ?? Country ?? "?"}, {Country ?? "?"} · {Isp ?? "?"}"
        : Error ?? "Lookup failed";
}

/// <summary>
/// IP geolocation client backed by ip-api.com's free endpoint (no API key, 45 req/min, HTTP only,
/// batch endpoint supports up to 100 addresses per request). Used to annotate traceroute hops
/// and arbitrary addresses on the Tools page. All timeouts are bounded.
/// </summary>
public sealed class GeoIpService
{
    private const string SingleEndpoint = "http://ip-api.com/json/{0}?fields=status,message,country,countryCode,regionName,city,isp,org,as,timezone,lat,lon,query";
    private const string BatchEndpoint = "http://ip-api.com/batch?fields=status,message,country,countryCode,regionName,city,isp,org,as,timezone,lat,lon,query";

    private readonly HttpClient _http;

    public GeoIpService(HttpClient? http = null)
    {
        _http = http ?? new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(8);
        try { _http.DefaultRequestHeaders.UserAgent.ParseAdd("NetworkDiagnosticSuiteProfessional/1.3"); } catch { }
    }

    public async Task<GeoIpInfo> LookupAsync(string ip, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ip)) return new GeoIpInfo(ip ?? "", false, null, null, null, null, null, null, null, null, null, null, "Enter an IP address.");
        try
        {
            using var response = await _http.GetAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, SingleEndpoint, Uri.EscapeDataString(ip.Trim())), ct);
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadFromJsonAsync<GeoIpPayload>(cancellationToken: ct);
            return ToInfo(payload);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return new GeoIpInfo(ip, false, null, null, null, null, null, null, null, null, null, null,
                ex is TaskCanceledException ? "Lookup timed out (8 s)." : ex.Message);
        }
    }

    /// <summary>Looks up up to 100 addresses in one batch request. Private/loopback ranges are answered locally.</summary>
    public async Task<IReadOnlyList<GeoIpInfo>> LookupBatchAsync(IEnumerable<string> addresses, CancellationToken ct = default)
    {
        var list = addresses
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(100)
            .ToList();
        if (list.Count == 0) return [];

        var results = new List<GeoIpInfo>();
        var publicIps = new List<string>();
        foreach (var address in list)
        {
            if (System.Net.IPAddress.TryParse(address, out var parsed) &&
                (System.Net.IPAddress.IsLoopback(parsed) || IsPrivate(parsed)))
            {
                results.Add(new GeoIpInfo(address, true, "Private network", null, null, null, "Local area network", null, null, null, null, null, null));
            }
            else publicIps.Add(address);
        }

        if (publicIps.Count > 0)
        {
            try
            {
                using var response = await _http.PostAsJsonAsync(BatchEndpoint, publicIps, ct);
                response.EnsureSuccessStatusCode();
                var payload = await response.Content.ReadFromJsonAsync<List<GeoIpPayload>>(cancellationToken: ct) ?? [];
                results.AddRange(payload.Select(ToInfo));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                results.AddRange(publicIps.Select(ip => new GeoIpInfo(ip, false, null, null, null, null, null, null, null, null, null, null,
                    ex is TaskCanceledException ? "Batch lookup timed out (8 s)." : ex.Message)));
            }
        }

        return results;
    }

    private static GeoIpInfo ToInfo(GeoIpPayload? payload) => payload is null
        ? new GeoIpInfo("", false, null, null, null, null, null, null, null, null, null, null, "Empty response.")
        : new GeoIpInfo(payload.Query ?? "", payload.Status == "success", payload.Country, payload.CountryCode,
            payload.RegionName, payload.City, payload.Isp, payload.Org, payload.As, payload.Timezone,
            payload.Lat, payload.Lon, payload.Status == "success" ? null : payload.Message ?? "Lookup failed.");

    private static bool IsPrivate(System.Net.IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        if (bytes.Length != 4) return false;
        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
            || (bytes[0] == 192 && bytes[1] == 168)
            || (bytes[0] == 169 && bytes[1] == 254)
            || bytes[0] >= 224;
    }

    private sealed record GeoIpPayload(
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("message")] string? Message,
        [property: JsonPropertyName("country")] string? Country,
        [property: JsonPropertyName("countryCode")] string? CountryCode,
        [property: JsonPropertyName("regionName")] string? RegionName,
        [property: JsonPropertyName("city")] string? City,
        [property: JsonPropertyName("isp")] string? Isp,
        [property: JsonPropertyName("org")] string? Org,
        [property: JsonPropertyName("as")] string? As,
        [property: JsonPropertyName("timezone")] string? Timezone,
        [property: JsonPropertyName("lat")] double? Lat,
        [property: JsonPropertyName("lon")] double? Lon,
        [property: JsonPropertyName("query")] string? Query);
}
