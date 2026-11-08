using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace NetworkDiagnostic.Network;

// ---------------------------------------------------------------------------
//  Subnet calculator (v1.2.0) — pure IPv4 math, no I/O, fully unit-testable.
// ---------------------------------------------------------------------------

public sealed record SubnetInfo(
    string Input, string Network, string Broadcast, string Mask, string Wildcard,
    string FirstHost, string LastHost, uint TotalAddresses, uint UsableHosts,
    int PrefixLength, bool IsPrivate, string NetworkClass, string BinMask)
{
    public string Summary => $"{Network}/{PrefixLength} · {UsableHosts:N0} usable host(s)";
}

public static class SubnetCalculator
{
    public static (bool Valid, string Error, SubnetInfo? Info) Compute(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return (false, "Enter an address in CIDR form, for example 192.168.1.10/24.", null);
        var parts = input.Trim().Split('/');
        if (parts.Length is < 1 or > 2)
            return (false, "Use the form address/prefixLength, for example 192.168.1.10/24.", null);
        if (!IPAddress.TryParse(parts[0].Trim(), out var address) || address.AddressFamily != AddressFamily.InterNetwork)
            return (false, "The address must be a valid IPv4 address.", null);
        var prefix = 24;
        if (parts.Length == 2)
        {
            if (!int.TryParse(parts[1].Trim(), out prefix) || prefix is < 0 or > 32)
                return (false, "The prefix length must be between 0 and 32.", null);
        }

        var ip = IpToUint(address);
        var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        var network = ip & mask;
        var broadcast = network | ~mask;
        var total = prefix >= 31 ? 1u << (32 - prefix) : (1u << (32 - prefix));
        var usable = prefix >= 31 ? total : total - 2;
        var first = prefix >= 31 ? network : network + 1;
        var last = prefix >= 31 ? broadcast : broadcast - 1;

        var firstOctet = (ip >> 24) & 0xFF;
        var @class = firstOctet < 128 ? "A" : firstOctet < 192 ? "B" : firstOctet < 224 ? "C" : firstOctet < 240 ? "D (multicast)" : "E (reserved)";
        var isPrivate = firstOctet == 10 || (firstOctet == 172 && ((ip >> 16) & 0xFF) is >= 16 and <= 31) || (firstOctet == 192 && ((ip >> 16) & 0xFF) == 168);

        var info = new SubnetInfo(
            input.Trim(), UintToIp(network), UintToIp(broadcast), UintToIp(mask), UintToIp(~mask),
            UintToIp(first), UintToIp(last), total, usable, prefix, isPrivate, @class, Convert.ToString(mask, 2).PadLeft(32, '0'));
        return (true, string.Empty, info);
    }

    public static uint IpToUint(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }

    public static string UintToIp(uint value) =>
        $"{(value >> 24) & 0xFF}.{(value >> 16) & 0xFF}.{(value >> 8) & 0xFF}.{value & 0xFF}";

    /// <summary>Returns the /24 network base ("192.168.1") for a local IPv4 address string.</summary>
    public static string? GuessLocalPrefix(string? ipv4)
    {
        if (!IPAddress.TryParse(ipv4, out var a) || a.AddressFamily != AddressFamily.InterNetwork) return null;
        var b = a.GetAddressBytes();
        return $"{b[0]}.{b[1]}.{b[2]}";
    }
}

// ---------------------------------------------------------------------------
//  Wi-Fi analyzer (v1.2.0) — parses `netsh wlan show networks mode=bssid`.
// ---------------------------------------------------------------------------

public sealed record WifiNetwork(
    string Ssid, string Bssid, int Channel, int SignalPercent, string Band, string Authentication, string? RadioType);

public sealed record WifiScanResult(bool Success, string? Error, IReadOnlyList<WifiNetwork> Networks, string Congestion)
{
    public static WifiScanResult Fail(string error) => new(false, error, [], string.Empty);
}

public interface IWifiAnalyzerService
{
    Task<WifiScanResult> ScanAsync(CancellationToken ct = default);
}

public sealed class WiFiAnalyzerService : IWifiAnalyzerService
{
    private static readonly Regex SsidRegex = new(@"^\s*SSID\s+\d+\s*:\s*(.*)$", RegexOptions.Compiled);
    private static readonly Regex BssidRegex = new(@"^\s*BSSID\s+\d+\s*:\s*([0-9A-FaF:]{17})", RegexOptions.Compiled);
    private static readonly Regex SignalRegex = new(@"^\s*Signal\s*:\s*(\d+)%", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ChannelRegex = new(@"^\s*Channel\s*:\s*(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RadioRegex = new(@"^\s*Radio type\s*:\s*(.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AuthRegex = new(@"^\s*Authentication\s*:\s*(.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public async Task<WifiScanResult> ScanAsync(CancellationToken ct = default)
    {
        string output;
        try
        {
            output = await CommandLineRunner.RunAsync("netsh", "wlan show networks mode=bssid", 15000, ct);
        }
        catch (Exception ex)
        {
            return WifiScanResult.Fail($"Wi-Fi scan requires Windows with a wireless adapter (netsh failed: {ex.Message}).");
        }
        if (output.Contains("The Wireless AutoConfig Service", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("not running", StringComparison.OrdinalIgnoreCase))
            return WifiScanResult.Fail("The WLAN AutoConfig service is not running, or the machine has no Wi-Fi adapter.");

        var networks = new List<WifiNetwork>();
        string? ssid = null, bssid = null, auth = null, radio = null;
        int? signal = null, channel = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            Match m;
            if ((m = SsidRegex.Match(line)) is { Success: true })
            {
                // A new SSID block begins; the previous BSSID record (if any) is complete.
                ssid = m.Groups[1].Value.Trim();
                bssid = null; signal = null; channel = null; auth = null; radio = null;
            }
            else if ((m = BssidRegex.Match(line)).Success)
            {
                if (bssid is not null && signal.HasValue && channel.HasValue)
                    networks.Add(new WifiNetwork(ssid ?? "(hidden)", bssid, channel.Value, signal.Value,
                        BandOf(channel.Value), auth ?? "Unknown", radio));
                bssid = m.Groups[1].Value;
                signal = null; channel = null; auth = null; radio = null;
            }
            else if ((m = SignalRegex.Match(line)).Success) signal = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            else if ((m = ChannelRegex.Match(line)).Success) channel = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            else if ((m = RadioRegex.Match(line)).Success) radio = m.Groups[1].Value.Trim();
            else if ((m = AuthRegex.Match(line)).Success) auth = m.Groups[1].Value.Trim();
        }
        if (bssid is not null && signal.HasValue && channel.HasValue)
            networks.Add(new WifiNetwork(ssid ?? "(hidden)", bssid, channel.Value, signal.Value, BandOf(channel.Value), auth ?? "Unknown", radio));

        if (networks.Count == 0)
            return WifiScanResult.Fail("No wireless networks were returned. The adapter may be disconnected or the output localized.");

        var congestion = networks.GroupBy(n => (Band: BandOf(n.Channel), n.Channel))
            .OrderByDescending(g => g.Count())
            .Select(g => $"{g.Key.Band} ch {g.Key.Channel}: {g.Count()}")
            .ToArray();
        return new WifiScanResult(true, null, networks, string.Join(" · ", congestion));
    }

    public static string BandOf(int channel) =>
        channel switch
        {
            <= 14 => "2.4 GHz",
            >= 149 and <= 177 => "5 GHz",   // UNII-3
            >= 32 and <= 68 => "5 GHz",     // UNII-1/2
            >= 69 and <= 148 => "5 GHz",    // DFS (100-144)
            _ => "5/6 GHz"                  // netsh channel numbering is ambiguous above 14 outside UNII ranges
        };
}

// ---------------------------------------------------------------------------
//  Public IP geolocation (v1.2.0) — ip-api.com free batch endpoint, graceful offline.
// ---------------------------------------------------------------------------

public sealed record GeoInfo(string Ip, string Country, string City, string Isp);

public sealed record GeoBatchResult(bool Success, string? Error, IReadOnlyList<GeoInfo> Items)
{
    public static GeoBatchResult Fail(string error) => new(false, error, []);
}

public interface IGeoIpService
{
    Task<GeoBatchResult> LookupAsync(IEnumerable<string> ips, CancellationToken ct = default);
}

public sealed class GeoIpService : IGeoIpService
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private static bool IsPublic(string ip) =>
        IPAddress.TryParse(ip, out var a) &&
        a.AddressFamily is AddressFamily.InterNetwork &&
        !IPAddress.IsLoopback(a) &&
        !a.ToString().StartsWith("10.") && !a.ToString().StartsWith("192.168.") &&
        !a.ToString().StartsWith("169.254.") &&
        !(a.ToString().StartsWith("172.") && byte.TryParse(a.ToString().Split('.')[1], out var second) && second is >= 16 and <= 31);

    public async Task<GeoBatchResult> LookupAsync(IEnumerable<string> ips, CancellationToken ct = default)
    {
        var targets = ips.Where(IsPublic).Distinct().Take(90).ToArray();
        if (targets.Length == 0) return new GeoBatchResult(true, null, []);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("NetworkDiagnosticSuiteProfessional/1.2");
            var url = "http://ip-api.com/batch?fields=status,country,city,isp,query";
            using var resp = await http.PostAsync(url, JsonContent.Create(targets), ct);
            resp.EnsureSuccessStatusCode();
            var payload = await resp.Content.ReadFromJsonAsync<List<GeoApiResponse>>(Json, ct);
            var items = (payload ?? [])
                .Where(p => p.Query is not null)
                .Select(p => new GeoInfo(p.Query!, p.Country ?? "-", p.City ?? "-", p.Isp ?? "-"))
                .ToList();
            return new GeoBatchResult(true, null, items);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return GeoBatchResult.Fail($"Geolocation is optional and needs Internet access ({ex.Message}).");
        }
    }

    private sealed record GeoApiResponse(
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("country")] string? Country,
        [property: JsonPropertyName("city")] string? City,
        [property: JsonPropertyName("isp")] string? Isp,
        [property: JsonPropertyName("query")] string? Query);
}

// ---------------------------------------------------------------------------
//  GitHub Releases update check (v1.2.0) — silent, opt-out, never blocks startup.
// ---------------------------------------------------------------------------

public sealed record UpdateInfo(string CurrentVersion, string LatestVersion, string ReleaseUrl, bool IsNewer);

public static class UpdateChecker
{
    public static Version ParseVersion(string text)
    {
        var cleaned = text.Trim().TrimStart('v', 'V').Split(' ')[0].Split('-')[0];
        return Version.TryParse(cleaned, out var v) ? v : new Version(0, 0, 0);
    }

    public static async Task<UpdateInfo?> CheckAsync(string repo, string currentVersion, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(repo) || !repo.Contains('/')) return null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("NetworkDiagnosticSuiteProfessional");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await http.GetAsync($"https://api.github.com/repos/{repo.Trim().TrimEnd('/')}/releases/latest", ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            var htmlUrl = doc.RootElement.TryGetProperty("html_url", out var u) ? u.GetString() : null;
            if (string.IsNullOrEmpty(tag)) return null;
            var latest = ParseVersion(tag);
            var current = ParseVersion(currentVersion);
            return new UpdateInfo(currentVersion, latest.ToString(), htmlUrl ?? $"https://github.com/{repo}/releases", latest > current);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.UriFormatException or InvalidOperationException)
        {
            return null;
        }
    }
}
