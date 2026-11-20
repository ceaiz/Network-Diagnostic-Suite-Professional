namespace NetworkDiagnostic.Network;

/// <summary>One well-known public DNS resolver offered by the DNS tools (v2.1.0).</summary>
/// <param name="Name">Display name (e.g. "Shecan").</param>
/// <param name="Primary">Primary resolver address.</param>
/// <param name="Secondary">Secondary resolver address, when the provider publishes one.</param>
/// <param name="Region">"IR" for Iranian providers, "Global" otherwise.</param>
public sealed record KnownDnsResolver(string Name, string Primary, string? Secondary, string Region,
    string? DohEndpoint = null, string? DotHostname = null);

/// <summary>
/// Catalog of well-known resolvers for the DNS benchmark and the one-click
/// system DNS apply (v2.1.0). Extends the four entries the benchmark has
/// always compared (System, Cloudflare, Google, Quad9 — see
/// <c>AppSettings.DnsResolvers</c>) with the Iranian providers Iranian users
/// most often switch to: Shecan and Electro (public anycast resolvers) and
/// Radar (the gaming resolver operated for Iranian users; its addresses are
/// in the 10.202.10.0/24 block its operator publishes for in-country use).
/// Addresses are the providers' published primaries/secondaries — the app
/// never invents resolver addresses.
/// </summary>
public static class KnownDnsResolvers
{
    public static IReadOnlyList<KnownDnsResolver> All { get; } =
    [
        new("Cloudflare", "1.1.1.1", "1.0.0.1", "Global", "https://cloudflare-dns.com/dns-query", "one.one.one.one"),
        new("Google", "8.8.8.8", "8.8.4.4", "Global", "https://dns.google/dns-query", "dns.google"),
        new("Quad9", "9.9.9.9", "149.112.112.112", "Global", "https://dns.quad9.net/dns-query", "dns.quad9.net"),
        new("Shecan", "178.22.122.100", "185.51.200.2", "IR"),
        new("Electro", "78.157.42.100", "78.157.42.101", "IR"),
        new("Radar", "10.202.10.10", "10.202.10.11", "IR"),
    ];

    /// <summary>Iranian providers only.</summary>
    public static IReadOnlyList<KnownDnsResolver> Iranian { get; } =
        [.. All.Where(r => r.Region == "IR")];

    /// <summary>Finds a catalog entry by display name (case-insensitive), or null.</summary>
    public static KnownDnsResolver? Find(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null
        : All.FirstOrDefault(r => string.Equals(r.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Resolver addresses to feed the existing DNS benchmark so the Iranian
    /// providers are compared alongside the global ones: the benchmark's own
    /// configured list is kept as-is and any catalog primary not already in it
    /// is appended (no duplicates, order-stable).
    /// </summary>
    public static IReadOnlyList<string> BenchmarkResolvers(IEnumerable<string> configured)
    {
        ArgumentNullException.ThrowIfNull(configured);
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in configured)
        {
            var trimmed = entry?.Trim() ?? string.Empty;
            if (trimmed.Length > 0 && seen.Add(trimmed)) result.Add(trimmed);
        }
        foreach (var resolver in All)
            if (seen.Add(resolver.Primary)) result.Add(resolver.Primary);
        return result;
    }
}
