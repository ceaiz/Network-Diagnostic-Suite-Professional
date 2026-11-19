namespace NetworkDiagnostic.Domain.Models;

public sealed record TopologyNode(
    string Id, string Label, string IpAddress, string? MacAddress,
    string Kind, bool Reachable, double? LatencyMs, double X, double Y,
    TopologyNodeHealth Health = TopologyNodeHealth.Unknown);

/// <summary>Health band of a topology node (v2.1.0), driving the live map's
/// green/yellow/red node colours.</summary>
public enum TopologyNodeHealth
{
    Unknown,
    Ok,
    Warning,
    Critical,
    Down
}

/// <summary>Pure health classification for topology nodes (v2.1.0).</summary>
public static class TopologyHealth
{
    /// <summary>
    /// Classifies one node: unreachable is Down; reachable without a latency
    /// measurement is Ok; latency at/above the critical threshold is Critical;
    /// at/above the warning threshold is Warning; otherwise Ok. Defaults match
    /// the AppSettings latency thresholds (150 / 400 ms).
    /// </summary>
    public static TopologyNodeHealth Classify(bool reachable, double? latencyMs,
        double warningMs = 150, double criticalMs = 400)
    {
        if (!reachable) return TopologyNodeHealth.Down;
        if (latencyMs is not { } latency) return TopologyNodeHealth.Ok;
        if (latency >= criticalMs) return TopologyNodeHealth.Critical;
        if (latency >= warningMs) return TopologyNodeHealth.Warning;
        return TopologyNodeHealth.Ok;
    }
}

public sealed record TopologyEdge(string FromId, string ToId, string Relation, bool Verified);

public sealed record TopologyGraph(
    IReadOnlyList<TopologyNode> Nodes, IReadOnlyList<TopologyEdge> Edges, DateTimeOffset BuiltAt);
