using System.Net.Http;
using System.Text.Json;

namespace NetworkDiagnostic.Network;

/// <summary>Geolocation details for a public IP address.</summary>
public sealed record GeoIpInfo(
    string Query, string? Country, string? CountryCode, string? Region, string? City,
    string? Timezone, string? Isp, string? Organization, string? AsNumber, double? Latitude, double? Longitude, string? Error);

/// <summary>
/// Resolves the geographic location and network owner of public IPs via the free
/// ip-api.com endpoint (no API key required). Fails gracefully when offline.
/// </summary>
public sealed class GeoIpService
{
    private readonly HttpClient _http;

    public GeoIpService() => _http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };

    public async Task<GeoIpInfo> QueryAsync(string ipAddress, CancellationToken ct = default)
    {
        var target = string.IsNullOrWhiteSpace(ipAddress) || ipAddress.Trim().Equals("me", StringComparison.OrdinalIgnoreCase)
            ? "" : ipAddress.Trim();
        try
        {
            var url = string.IsNullOrEmpty(target)
                ? "http://ip-api.com/json/?fields=status,message,country,countryCode,regionName,city,timezone,isp,org,as,lat,lon,query"
                : $"http://ip-api.com/json/{Uri.EscapeDataString(target)}?fields=status,message,country,countryCode,regionName,city,timezone,isp,org,as,lat,lon,query";
            using var response = await _http.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;
            if (root.TryGetProperty("status", out var status) && status.GetString() == "fail")
                return new GeoIpInfo(target, null, null, null, null, null, null, null, null, null, null,
                    root.TryGetProperty("message", out var msg) ? msg.GetString() : "Lookup failed.");
            return new GeoIpInfo(
                root.TryGetProperty("query", out var q) ? q.GetString() : target,
                Str(root, "country"), Str(root, "countryCode"), Str(root, "regionName"), Str(root, "city"),
                Str(root, "timezone"), Str(root, "isp"), Str(root, "org"), Str(root, "as"),
                Num(root, "lat"), Num(root, "lon"), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException
            or JsonException or InvalidOperationException or TimeoutException)
        {
            return new GeoIpInfo(target, null, null, null, null, null, null, null, null, null, null,
                "Geolocation lookup failed: " + ex.Message);
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    }
}
