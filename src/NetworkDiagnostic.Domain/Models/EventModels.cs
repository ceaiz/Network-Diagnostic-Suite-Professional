namespace NetworkDiagnostic.Domain.Models;

public enum EventSeverity { Healthy, Informational, Warning, Critical }

public enum EventCategory
{
    Connectivity, Gateway, Dns, Latency, PacketLoss, Jitter,
    Http, Monitoring, Diagnostic, Security, Bandwidth, System
}

public sealed record NetworkEvent(
    DateTimeOffset Timestamp, EventCategory Category, EventSeverity Severity,
    string Target, string Message, string Evidence, long? SessionId = null)
{
    public string CategoryName => Category.ToString();
    public string SeverityName => Severity.ToString();
}
