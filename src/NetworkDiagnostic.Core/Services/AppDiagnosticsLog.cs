namespace NetworkDiagnostic.Core.Services;

public sealed record DiagnosticsLogEntry(DateTimeOffset TimeUtc, string Category, string Message);

public static class DiagnosticsCategories
{
    public const string Dashboard = "Dashboard";
    public const string Notifications = "Notifications";
    public const string Telegram = "Telegram";
    public const string MultiTarget = "MultiTarget";
    public const string Discovery = "Discovery";
    public const string SpeedTest = "SpeedTest";
    public const string Topology = "Topology";
    public const string Service = "Service";
    public const string Traffic = "Traffic";
}

/// <summary>Thread-safe in-memory ring buffer (cap 500) for app diagnostics.
/// Newest entries are last in <see cref="Snapshot"/>.</summary>
public sealed class AppDiagnosticsLog
{
    public const int Capacity = 500;
    private readonly object _sync = new();
    private readonly Queue<DiagnosticsLogEntry> _entries = new();

    public event EventHandler? EntryAdded;

    public void Add(string category, string message)
    {
        var entry = new DiagnosticsLogEntry(DateTimeOffset.UtcNow, category ?? string.Empty, message ?? string.Empty);
        lock (_sync)
        {
            _entries.Enqueue(entry);
            while (_entries.Count > Capacity) _entries.Dequeue();
        }
        EntryAdded?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<DiagnosticsLogEntry> Snapshot()
    {
        lock (_sync) return [.. _entries];
    }
}
