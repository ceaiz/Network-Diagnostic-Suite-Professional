using System.Net;
using System.Net.Http;
using System.Net.Sockets;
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
public sealed class GeoIpService : IDisposable
{
    private const string Endpoint = "https://ipwho.is/";
    private readonly HttpClient _http;

    // v2.4.0 (Phase 0, CA1001): the service owns its HttpClient. The DI
    // singleton is disposed by the container; ad-hoc instances (route map)
    // are disposed by their call site.
    public void Dispose() => _http.Dispose();
    private readonly string? _endpointTemplate;

    /// <param name="endpointTemplate">
    /// Optional URL template (mirrors <c>AppSettings.GeoIpEndpoint</c>) containing
    /// <c>{ip}</c>, e.g. <c>"https://ipwho.is/{ip}"</c> or a self-hosted endpoint returning
    /// the same JSON shape. Null/empty keeps the built-in ipwho.is behaviour.
    /// </param>
    public GeoIpService(string? endpointTemplate = null)
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        _endpointTemplate = string.IsNullOrWhiteSpace(endpointTemplate) ? null : endpointTemplate.Trim();
    }

    /// <summary>
    /// Builds the request URL for <paramref name="target"/> (empty = the caller's own
    /// address). With a template, <c>{ip}</c> is replaced by the URL-escaped target;
    /// without one the built-in ipwho.is endpoint is used exactly as before. Pure and
    /// side-effect free so the substitution can be unit-tested without network access.
    /// </summary>
    public static string BuildUrl(string? endpointTemplate, string target)
    {
        target ??= string.Empty;
        if (!string.IsNullOrWhiteSpace(endpointTemplate))
            return endpointTemplate.Trim().Replace("{ip}", Uri.EscapeDataString(target), StringComparison.Ordinal);
        return string.IsNullOrEmpty(target) ? Endpoint : Endpoint + Uri.EscapeDataString(target);
    }

    /// <summary>
    /// True when <paramref name="ipAddress"/> is a globally routable unicast address:
    /// RFC 1918 private ranges, loopback, link-local, CGNAT (100.64.0.0/10), multicast,
    /// reserved and IPv6 unique-local / link-local addresses are all excluded. Pure and
    /// side-effect free so the classification can be unit-tested.
    /// </summary>
    public static bool IsPublicIp(string? ipAddress)
    {
        if (string.IsNullOrWhiteSpace(ipAddress) || !IPAddress.TryParse(ipAddress.Trim(), out var ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return false;
        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            if (bytes[0] == 10) return false;                                   // 10.0.0.0/8 private
            if (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) return false;   // 172.16.0.0/12 private
            if (bytes[0] == 192 && bytes[1] == 168) return false;               // 192.168.0.0/16 private
            if (bytes[0] == 100 && bytes[1] is >= 64 and <= 127) return false;  // 100.64.0.0/10 CGNAT
            if (bytes[0] == 169 && bytes[1] == 254) return false;               // link-local
            if (bytes[0] == 0) return false;                                    // "this network" / unspecified
            if (bytes[0] >= 224) return false;                                  // multicast + reserved
            return true;
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.Equals(IPAddress.IPv6Any)) return false;
            if ((bytes[0] & 0xFE) == 0xFC) return false;                        // fc00::/7 unique local
            if (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80) return false;    // fe80::/10 link-local
            if (bytes[0] == 0xFF) return false;                                 // multicast
            return true;
        }
        return false;
    }

    public async Task<GeoIpInfo> QueryAsync(string ipAddress, CancellationToken ct = default)
    {
        var target = string.IsNullOrWhiteSpace(ipAddress) || ipAddress.Trim().Equals("me", StringComparison.OrdinalIgnoreCase)
            ? "" : ipAddress.Trim();
        try
        {
            var url = BuildUrl(_endpointTemplate, target);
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

    /// <summary>
    /// Geolocates a traceroute's hop addresses in one call. Private, loopback and other
    /// non-public addresses (see <see cref="IsPublicIp"/>) are skipped, duplicates are
    /// looked up once, and failures are isolated per address — a failed hop appears in
    /// the result with a non-empty <see cref="GeoIpInfo.Error"/> instead of failing the
    /// batch. Keys are the hop addresses as supplied (trimmed).
    /// </summary>
    public async Task<IReadOnlyDictionary<string, GeoIpInfo>> GeolocateRouteAsync(
        IEnumerable<string> hopIps, CancellationToken ct = default)
    {
        var distinct = (hopIps ?? [])
            .Where(ip => !string.IsNullOrWhiteSpace(ip))
            .Select(ip => ip.Trim())
            .Where(IsPublicIp)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var results = new Dictionary<string, GeoIpInfo>(StringComparer.OrdinalIgnoreCase);
        if (distinct.Length == 0) return results;

        var lookups = await Task.WhenAll(distinct.Select(async ip =>
        {
            try
            {
                return (Ip: ip, Info: await QueryAsync(ip, ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // QueryAsync already fails gracefully; this guards the batch contract regardless.
                return (Ip: ip, Info: new GeoIpInfo(ip, null, null, null, null, null, null, null, null, null, null,
                    "Geolocation lookup failed (unavailable): " + ex.Message));
            }
        }));
        foreach (var (ip, info) in lookups) results[ip] = info;
        return results;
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
