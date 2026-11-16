using System.Globalization;

namespace NetworkDiagnostic.Network;

/// <summary>One interface row assembled from the SNMP ifTable (v2.0.0).</summary>
/// <param name="Index">ifIndex — the trailing sub-identifier shared by the row's columns.</param>
/// <param name="Name">ifDescr, or <c>"if{Index}"</c> when the agent returned no description.</param>
/// <param name="OperStatus">Readable ifOperStatus: up / down / testing / unknown /
/// dormant / notPresent / lowerLayerDown (the raw value when unrecognised).</param>
/// <param name="InOctets">ifInOctets counter (32-bit, wraps on the agent), 0 when absent.</param>
/// <param name="OutOctets">ifOutOctets counter (32-bit, wraps on the agent), 0 when absent.</param>
public sealed record SnmpInterface(
    int Index, string Name, string OperStatus, ulong InOctets, ulong OutOctets);

/// <summary>
/// Pure SNMP value mapping (v2.0.0): turns plain OID → string variable bindings —
/// exactly as a SharpSnmpLib <c>Variable.Data.ToString()</c> / typed conversion
/// produces them — into typed results. No network access lives here, so every
/// rule (interface assembly, oper-status names, TimeTicks uptime) is unit-tested
/// from synthetic dictionaries.
/// </summary>
public static class SnmpMapping
{
    /// <summary>sysUpTime.0 — TimeTicks (hundredths of a second since the agent restarted).</summary>
    public const string SysUpTimeOid = "1.3.6.1.2.1.1.3.0";
    /// <summary>sysName.0 — the agent's administratively assigned name.</summary>
    public const string SysNameOid = "1.3.6.1.2.1.1.5.0";
    /// <summary>ifDescr column prefix; the interface index follows as the last sub-identifier.</summary>
    public const string IfDescrPrefix = "1.3.6.1.2.1.2.2.1.2";
    /// <summary>ifOperStatus column prefix (1=up, 2=down, 3=testing, …).</summary>
    public const string IfOperStatusPrefix = "1.3.6.1.2.1.2.2.1.8";
    /// <summary>ifInOctets column prefix (Counter32).</summary>
    public const string IfInOctetsPrefix = "1.3.6.1.2.1.2.2.1.10";
    /// <summary>ifOutOctets column prefix (Counter32).</summary>
    public const string IfOutOctetsPrefix = "1.3.6.1.2.1.2.2.1.16";
    /// <summary>ifTable root, walked with GETBULK by <see cref="SnmpMonitorService"/>.</summary>
    public const string IfTableOid = "1.3.6.1.2.1.2.2";

    /// <summary>Converts SNMP TimeTicks (1 tick = 10 ms) to a <see cref="TimeSpan"/>.</summary>
    public static TimeSpan UptimeFromTicks(uint ticks) => TimeSpan.FromMilliseconds(ticks * 10.0);

    /// <summary>Parses a TimeTicks string value into an uptime; null when absent/unparseable.</summary>
    public static TimeSpan? TryParseUptime(string? rawTicks) =>
        uint.TryParse(rawTicks?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks)
            ? UptimeFromTicks(ticks)
            : null;

    /// <summary>Extracts the uptime from a varbind dictionary (sysUpTime.0); null when missing.</summary>
    public static TimeSpan? GetUptime(IReadOnlyDictionary<string, string> varbinds) =>
        varbinds is not null && varbinds.TryGetValue(SysUpTimeOid, out var raw)
            ? TryParseUptime(raw)
            : null;

    /// <summary>Extracts sysName.0 from a varbind dictionary; null when missing/blank.</summary>
    public static string? GetSysName(IReadOnlyDictionary<string, string> varbinds) =>
        varbinds is not null && varbinds.TryGetValue(SysNameOid, out var raw) && !string.IsNullOrWhiteSpace(raw)
            ? raw.Trim()
            : null;

    /// <summary>
    /// Formats an uptime compactly: <c>"2d 03:04:05"</c> when it spans days,
    /// otherwise <c>"03:04:05"</c>. Negative spans clamp to zero.
    /// </summary>
    public static string FormatUptime(TimeSpan uptime)
    {
        if (uptime < TimeSpan.Zero) uptime = TimeSpan.Zero;
        var clock = $"{(int)uptime.TotalHours % 24:D2}:{uptime.Minutes:D2}:{uptime.Seconds:D2}";
        return uptime.Days > 0 ? $"{uptime.Days}d {clock}" : clock;
    }

    /// <summary>Formats a raw TimeTicks count via <see cref="FormatUptime(TimeSpan)"/>.</summary>
    public static string FormatUptime(uint ticks) => FormatUptime(UptimeFromTicks(ticks));

    /// <summary>Maps an ifOperStatus value (numeric string or integer) to its readable name.</summary>
    public static string MapOperStatus(string? raw) =>
        int.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? MapOperStatus(value)
            : string.IsNullOrWhiteSpace(raw) ? "unknown" : raw.Trim();

    /// <summary>Maps an ifOperStatus integer to its readable name (RFC 2863).</summary>
    public static string MapOperStatus(int value) => value switch
    {
        1 => "up",
        2 => "down",
        3 => "testing",
        4 => "unknown",
        5 => "dormant",
        6 => "notPresent",
        7 => "lowerLayerDown",
        _ => value.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// Assembles interface rows from a flat varbind dictionary. Keys are full
    /// column OIDs with the ifIndex appended (<c>"{column}.{index}"</c>); rows are
    /// keyed by that index and returned in ascending index order. An interface
    /// appears when any of its four columns is present; missing counters read 0
    /// and a missing description falls back to <c>"if{index}"</c>.
    /// </summary>
    public static IReadOnlyList<SnmpInterface> MapInterfaces(IReadOnlyDictionary<string, string> varbinds)
    {
        ArgumentNullException.ThrowIfNull(varbinds);
        var names = new Dictionary<int, string>();
        var statuses = new Dictionary<int, string>();
        var inOctets = new Dictionary<int, ulong>();
        var outOctets = new Dictionary<int, ulong>();
        var indexes = new SortedSet<int>();

        foreach (var (oid, value) in varbinds)
        {
            if (TrySplitColumn(oid, IfDescrPrefix, out var index))
            {
                names[index] = value?.Trim() ?? string.Empty;
                indexes.Add(index);
            }
            else if (TrySplitColumn(oid, IfOperStatusPrefix, out index))
            {
                statuses[index] = MapOperStatus(value);
                indexes.Add(index);
            }
            else if (TrySplitColumn(oid, IfInOctetsPrefix, out index))
            {
                inOctets[index] = ParseCounter(value);
                indexes.Add(index);
            }
            else if (TrySplitColumn(oid, IfOutOctetsPrefix, out index))
            {
                outOctets[index] = ParseCounter(value);
                indexes.Add(index);
            }
        }

        var result = new List<SnmpInterface>(indexes.Count);
        foreach (var index in indexes)
        {
            var name = names.TryGetValue(index, out var n) && !string.IsNullOrWhiteSpace(n)
                ? n
                : $"if{index}";
            result.Add(new SnmpInterface(
                index,
                name,
                statuses.TryGetValue(index, out var s) ? s : "unknown",
                inOctets.TryGetValue(index, out var i) ? i : 0UL,
                outOctets.TryGetValue(index, out var o) ? o : 0UL));
        }
        return result;
    }

    /// <summary>
    /// Splits <c>"{columnPrefix}.{index}"</c>. Returns false for the bare column
    /// OID, a different column, or a non-numeric suffix. The dot boundary matters:
    /// column .10 (ifInOctets) must not match an OID under column .1.
    /// </summary>
    public static bool TrySplitColumn(string? oid, string columnPrefix, out int index)
    {
        index = 0;
        if (string.IsNullOrWhiteSpace(oid) || string.IsNullOrWhiteSpace(columnPrefix)) return false;
        var trimmed = oid.Trim().TrimStart('.');
        var prefix = columnPrefix.Trim().TrimStart('.');
        if (!trimmed.StartsWith(prefix + ".", StringComparison.Ordinal)) return false;
        var suffix = trimmed[(prefix.Length + 1)..];
        // Only a single trailing sub-identifier is a row key; deeper suffixes are not ifTable rows.
        if (suffix.Contains('.')) return false;
        return int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out index) && index >= 0;
    }

    private static ulong ParseCounter(string? raw) =>
        ulong.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0UL;
}
