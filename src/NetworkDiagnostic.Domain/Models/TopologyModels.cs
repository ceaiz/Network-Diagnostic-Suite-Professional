namespace NetworkDiagnostic.Domain.Models;

public sealed record TopologyNode(
    string Id, string Label, string IpAddress, string? MacAddress,
    string Kind, bool Reachable, double? LatencyMs, double X, double Y);

public sealed record TopologyEdge(string FromId, string ToId, string Relation, bool Verified);

public sealed record TopologyGraph(
    IReadOnlyList<TopologyNode> Nodes, IReadOnlyList<TopologyEdge> Edges, DateTimeOffset BuiltAt);
