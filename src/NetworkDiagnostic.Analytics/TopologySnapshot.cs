using System.Text.Json;
using System.Text.Json.Serialization;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Analytics;

/// <summary>A frozen topology graph at a point in time (v2.2.0), round-trippable
/// through JSON using the real model (not the lossy anonymous export).</summary>
public sealed record TopologySnapshot(TopologyGraph Graph, DateTimeOffset TakenUtc)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static TopologySnapshot? FromJson(string json) =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<TopologySnapshot>(json, JsonOptions);

    public static string Serialize(TopologySnapshot snapshot) => snapshot.ToJson();
    public static TopologySnapshot? Deserialize(string json) => FromJson(json);
}

public sealed record TopologyDiff(
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Removed,
    IReadOnlyList<string> Changed)
{
    public bool IsEmpty => Added.Count == 0 && Removed.Count == 0 && Changed.Count == 0;
}

/// <summary>Pure topology diff (v2.2.0), following SessionComparer's placement.
/// Nodes are matched MAC-first, then IP, then Id — so a DHCP address change
/// under the same MAC is a change, not a remove+add. X/Y positions are ignored.</summary>
public static class TopologyDiffer
{
    public static TopologyDiff Compare(TopologySnapshot older, TopologySnapshot newer)
    {
        ArgumentNullException.ThrowIfNull(older);
        ArgumentNullException.ThrowIfNull(newer);
        var oldNodes = older.Graph.Nodes ?? [];
        var newNodes = newer.Graph.Nodes ?? [];

        var matchedOld = new HashSet<TopologyNode>();
        var matchedNew = new HashSet<TopologyNode>();
        var changed = new List<string>();

        foreach (var n in newNodes)
        {
            var o = FindMatch(n, oldNodes, matchedOld);
            if (o is null) continue;
            matchedOld.Add(o); matchedNew.Add(n);
            var changes = new List<string>();
            if (!string.Equals(o.IpAddress, n.IpAddress, StringComparison.OrdinalIgnoreCase))
                changes.Add($"address {o.IpAddress} -> {n.IpAddress}");
            if (!string.Equals(o.MacAddress ?? "", n.MacAddress ?? "", StringComparison.OrdinalIgnoreCase)
                && !(string.IsNullOrWhiteSpace(o.MacAddress) && string.IsNullOrWhiteSpace(n.MacAddress)))
                changes.Add($"MAC {o.MacAddress ?? "—"} -> {n.MacAddress ?? "—"}");
            if (o.Health != n.Health)
                changes.Add($"health {o.Health} -> {n.Health}");
            if (o.Reachable != n.Reachable)
                changes.Add($"reachable {o.Reachable} -> {n.Reachable}");
            if (changes.Count > 0)
                changed.Add($"{Describe(n)}: {string.Join("; ", changes)}");
        }

        var added = newNodes.Where(n => !matchedNew.Contains(n)).Select(Describe).ToList();
        var removed = oldNodes.Where(o => !matchedOld.Contains(o)).Select(Describe).ToList();
        return new TopologyDiff(added, removed, changed);
    }

    // Alias matching the audit's naming.
    public static TopologyDiff Diff(TopologySnapshot older, TopologySnapshot newer) => Compare(older, newer);

    private static TopologyNode? FindMatch(TopologyNode candidate, IReadOnlyList<TopologyNode> pool, HashSet<TopologyNode> used)
    {
        // MAC first (both sides must carry one)
        if (!string.IsNullOrWhiteSpace(candidate.MacAddress))
        {
            var byMac = pool.FirstOrDefault(p => !used.Contains(p) && !string.IsNullOrWhiteSpace(p.MacAddress)
                && string.Equals(NormalizeMac(p.MacAddress), NormalizeMac(candidate.MacAddress), StringComparison.OrdinalIgnoreCase));
            if (byMac is not null) return byMac;
        }
        // Then IP
        if (!string.IsNullOrWhiteSpace(candidate.IpAddress))
        {
            var byIp = pool.FirstOrDefault(p => !used.Contains(p)
                && string.Equals(p.IpAddress, candidate.IpAddress, StringComparison.OrdinalIgnoreCase));
            if (byIp is not null) return byIp;
        }
        // Then Id
        return pool.FirstOrDefault(p => !used.Contains(p) && string.Equals(p.Id, candidate.Id, StringComparison.Ordinal));
    }

    private static string NormalizeMac(string? mac) => (mac ?? "").Replace("-", ":").Replace(".", ":").Trim().ToUpperInvariant();

    private static string Describe(TopologyNode n) =>
        $"{n.Label} ({n.IpAddress}{(string.IsNullOrWhiteSpace(n.MacAddress) ? "" : ", " + n.MacAddress)}, {n.Kind}, {n.Health})";
}
