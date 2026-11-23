using System.Net;
using System.Net.Sockets;
using MaxMind.Db;

namespace NetworkDiagnostic.Network;

/// <summary>Local (offline DB-IP) GeoIP / ASN lookup result.</summary>
/// <param name="CountryCode">ISO country code, e.g. "US", when known.</param>
/// <param name="CountryName">English country name, when known.</param>
/// <param name="Organization">Autonomous system organization, when known.</param>
/// <param name="AutonomousSystemNumber">ASN, when known.</param>
public sealed record LocalGeoIpInfo(string? CountryCode, string? CountryName, string? Organization, int? AutonomousSystemNumber);

/// <summary>
/// Offline GeoIP lookups against DB-IP free lite databases
/// (DB-IP free, CC BY 4.0 — attribution required: "IP geolocation by DB-IP").
/// The .mmdb files are NOT shipped in the repo or the assembly (the snapshot
/// mechanism is text-only); <see cref="GeoIpDatabaseUpdater"/> downloads them
/// at runtime into a caller-supplied directory, and this class opens the two
/// files in the directory given to the constructor. Missing files make
/// lookups return null; the constructor never throws for a missing database.
/// Private, loopback and link-local addresses return null without touching
/// the databases. Lookups are serialized with a lock, so thread-safety does
/// not depend on the Reader implementation.
/// </summary>
public sealed class LocalGeoIpDatabase : IDisposable
{
    /// <summary>File name of the country database.</summary>
    public const string CountryFileName = "dbip-country-lite.mmdb";
    /// <summary>File name of the ASN database.</summary>
    public const string AsnFileName = "dbip-asn-lite.mmdb";

    private readonly Reader? _countryReader;
    private readonly Reader? _asnReader;
    private readonly object _gate = new();
    private bool _disposed;

    /// <summary>
    /// Opens the databases in <paramref name="databaseDirectory"/> (a directory
    /// containing <see cref="CountryFileName"/> and <see cref="AsnFileName"/>).
    /// A null/missing directory or missing files simply disable lookups.
    /// </summary>
    public LocalGeoIpDatabase(string? databaseDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(databaseDirectory))
        {
            var countryPath = Path.Combine(databaseDirectory, CountryFileName);
            var asnPath = Path.Combine(databaseDirectory, AsnFileName);
            if (File.Exists(countryPath)) _countryReader = TryOpenFile(countryPath);
            if (File.Exists(asnPath)) _asnReader = TryOpenFile(asnPath);
        }
    }

    /// <summary>True when at least one database was loaded.</summary>
    public bool IsAvailable => _countryReader is not null || _asnReader is not null;

    /// <summary>Looks up an address; null for private/reserved addresses or missing data.</summary>
    public LocalGeoIpInfo? Lookup(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);
        if (_disposed) return null;
        if (IsPrivateOrReserved(ip)) return null;

        var target = ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
        Dictionary<string, object>? countryData = null;
        Dictionary<string, object>? asnData = null;

        lock (_gate)
        {
            if (_countryReader is not null)
            {
                try { countryData = _countryReader.Find<Dictionary<string, object>>(target); }
                catch (Exception) { /* corrupt/mismatched DB: no data */ }
            }
            if (_asnReader is not null)
            {
                try { asnData = _asnReader.Find<Dictionary<string, object>>(target); }
                catch (Exception) { /* corrupt/mismatched DB: no data */ }
            }
        }

        return MapResults(countryData, asnData);
    }

    /// <summary>
    /// Maps raw DB-IP records to a result (the testable seam over the mmdb
    /// record layout). Country record: <c>country.iso_code</c>,
    /// <c>country.names.en</c>. ASN record:
    /// <c>autonomous_system_organization</c>, <c>autonomous_system_number</c>.
    /// Returns null when neither record carries any usable field.
    /// </summary>
    public static LocalGeoIpInfo? MapResults(
        IReadOnlyDictionary<string, object>? countryData, IReadOnlyDictionary<string, object>? asnData)
    {
        string? countryCode = null;
        string? countryName = null;
        string? organization = null;
        int? asn = null;

        if (countryData is not null && GetDict(countryData, "country") is { } country)
        {
            countryCode = GetString(country, "iso_code");
            if (GetDict(country, "names") is { } names)
            {
                countryName = GetString(names, "en");
            }
        }
        if (asnData is not null)
        {
            organization = GetString(asnData, "autonomous_system_organization");
            asn = GetInt(asnData, "autonomous_system_number");
        }

        var found = countryCode is not null || countryName is not null || organization is not null || asn is not null;
        return found ? new LocalGeoIpInfo(countryCode, countryName, organization, asn) : null;
    }

    /// <summary>True for loopback, private, link-local, multicast and unspecified addresses.</summary>
    public static bool IsPrivateOrReserved(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return true;
        var target = ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
        var bytes = target.GetAddressBytes();
        if (target.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] switch
            {
                10 => true,                                        // 10/8
                127 => true,                                       // loopback
                169 => bytes[1] == 254,                            // link-local
                172 => bytes[1] is >= 16 and <= 31,                // 172.16/12
                192 => bytes[1] == 168,                            // 192.168/16
                100 => bytes[1] is >= 64 and <= 127,               // CGNAT 100.64/10
                >= 224 => true,                                    // multicast/reserved
                _ => false,
            };
        }
        // IPv6: fe80::/10 link-local, fc00::/7 unique-local, ff00::/8 multicast.
        return (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80) ||
               (bytes[0] & 0xFE) == 0xFC ||
               bytes[0] == 0xFF;
    }

    private static Reader? TryOpenFile(string path)
    {
        try { return new Reader(path); }
        catch (Exception) { return null; }
    }

    private static IReadOnlyDictionary<string, object>? GetDict(IReadOnlyDictionary<string, object> data, string key)
    {
        return data.TryGetValue(key, out var value) ? value as IReadOnlyDictionary<string, object> : null;
    }

    private static string? GetString(IReadOnlyDictionary<string, object> data, string key)
    {
        return data.TryGetValue(key, out var value) ? value as string : null;
    }

    private static int? GetInt(IReadOnlyDictionary<string, object> data, string key)
    {
        if (!data.TryGetValue(key, out var value) || value is null) return null;
        return value switch
        {
            int i => i,
            long l => (int)l,
            uint u => (int)u,
            ulong ul => (int)ul,
            double d => (int)d,
            _ => null,
        };
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _countryReader?.Dispose();
        _asnReader?.Dispose();
        GC.SuppressFinalize(this);
    }
}
