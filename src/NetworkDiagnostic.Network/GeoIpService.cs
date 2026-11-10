using System.Net.Http;
using System.Text.Json;

namespace NetworkDiagnostic.Network;

/// <summary>Geolocation details for a public IP address.</summary>
public sealed record GeoIpInfo(
    string Query, string? Country, string? CountryCode, string? Region, string? City,
    string? Timezone, string? Isp, string? Organization, string? AsNumber, double? Latitude, double? Longitude, string? Error);

/// <summary>
/// Resolves the geographic location and network owner of public IPs via the free
/// <c>https://ipwho.is</c> endpoint (no API key required). All traffic is HTTPS; the plain-HTTP
/// ip-api.com endpoint was replaced in v1.5.1 for privacy. Fails gracefully — callers receive
/// a result with a non-empty <see cref="GeoIpInfo.Error"/> instead of an exception.
/// </summary>
public sealed class GeoIpService
{
    private const string Endpoint = "https://ipwho.is/";
    private readonly HttpClient _http;

    public GeoIpService() => _http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };

    public async Task<GeoIpInfo> QueryAsync(string ipAddress, CancellationToken ct = default)
    {
        var target = string.IsNullOrWhiteSpace(ipAddress) || ipAddress.Trim().Equals("me", StringComparison.OrdinalIgnoreCase)
            ? "" : ipAddress.Trim();
        try
        {
            var url = string.IsNullOrEmpty(target)
                ? Endpoint
                : $"{Endpoint}{Uri.EscapeDataString(target)}";
            using var response = await _http.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            return Parse(target, doc.RootElement);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException
            or JsonException or InvalidOperationException or TimeoutException)
        {
            return new GeoIpInfo(target, null, null, null, null, null, null, null, null, null, null,
                "Geolocation lookup failed (unavailable): " + ex.Message);
        }
    }

    /// <summary>Maps an ipwho.is JSON payload to <see cref="GeoIpInfo"/>. Public and side-effect
    /// free so the mapping can be unit-tested without network access.</summary>
    public static GeoIpInfo Parse(string target, JsonElement root)
    {
        if (root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False)
            return new GeoIpInfo(target, null, null, null, null, null, null, null, null, null, null,
                root.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String
                    ? msg.GetString()
                    : "Lookup failed for this address.");
        var timezone = Str(root, "timezone") ?? ObjStr(root, "timezone", "id");
        var asn = ObjStr(root, "connection", "asn");
        var asNumber = string.IsNullOrEmpty(asn) ? null : (asn.StartsWith("AS", StringComparison.OrdinalIgnoreCase) ? asn : "AS" + asn);
        return new GeoIpInfo(
            Str(root, "ip") ?? target,
            Str(root, "country"), Str(root, "country_code"), Str(root, "region"), Str(root, "city"),
            timezone,
            ObjStr(root, "connection", "isp"), ObjStr(root, "connection", "org"), asNumber,
            Num(root, "latitude"), Num(root, "longitude"), null);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? ObjStr(JsonElement e, string parent, string name)
    {
        if (!e.TryGetProperty(parent, out var p) || p.ValueKind != JsonValueKind.Object) return null;
        if (p.TryGetProperty(name, out var v))
        {
            return v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null
            };
        }
        return null;
    }

    private static double? Num(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    }
}
