using System.Diagnostics;
using Microsoft.Extensions.Logging;
using NetworkDiagnostic.Core.Services;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Startup milestone timing (v2.3.0, Task 1/4). A process-wide stopwatch
/// starts at the earliest moment this type is touched (App.OnStartup's first
/// statement); each milestone is recorded into the Diagnostics Log (category
/// "Service") so real Windows users get real numbers in-app, on their own
/// machine, instead of a developer estimate. Milestones are also kept in
/// memory for tests and for the final summary entry.
/// </summary>
public sealed class StartupTimeline
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private readonly AppDiagnosticsLog? _diagnostics;
    private readonly ILogger? _logger;
    private readonly object _sync = new();
    private readonly List<(string Name, TimeSpan Elapsed)> _marks = [];

    public StartupTimeline(AppDiagnosticsLog? diagnostics = null, ILogger? logger = null)
    {
        _diagnostics = diagnostics;
        _logger = logger;
    }

    /// <summary>Elapsed time since process start (as first observed by this type).</summary>
    public static TimeSpan ElapsedSinceProcessStart => Clock.Elapsed;

    public void Mark(string milestone)
    {
        var elapsed = Clock.Elapsed;
        lock (_sync) _marks.Add((milestone, elapsed));
        var message = $"Startup milestone: {milestone} at {elapsed.TotalMilliseconds:F0} ms after process start.";
        try { _diagnostics?.Add(DiagnosticsCategories.Service, message); }
        catch (Exception) { /* diagnostics must never break startup */ }
        try { _logger?.LogInformation("{StartupMilestone}", message); }
        catch (Exception) { /* logging must never break startup */ }
    }

    public IReadOnlyList<(string Name, TimeSpan Elapsed)> Marks
    {
        get { lock (_sync) return [.. _marks]; }
    }
}

/// <summary>
/// Ordered deferred-start queue (v2.3.0, Task 1). Non-essential services are
/// registered during startup but only executed — sequentially, in
/// registration order, each fault-isolated and logged — once the main window
/// has been shown and the database is ready. Sequential execution is
/// deliberate: it preserves the relative start order the old synchronous
/// OnStartup had (dashboard before Telegram before widget, and so on) while
/// moving the work off the first-paint path. A failing item is recorded in
/// the Diagnostics Log and never prevents later items from starting.
/// </summary>
public sealed class DeferredStartupScheduler
{
    private readonly List<(string Name, Func<Task> Start)> _items = [];
    private readonly AppDiagnosticsLog? _diagnostics;
    private readonly ILogger? _logger;
    private int _ran;

    public DeferredStartupScheduler(AppDiagnosticsLog? diagnostics = null, ILogger? logger = null)
    {
        _diagnostics = diagnostics;
        _logger = logger;
    }

    public int Count => _items.Count;
    public bool HasRun => Volatile.Read(ref _ran) == 1;

    public void Enqueue(string name, Action start) =>
        EnqueueAsync(name, () => { start(); return Task.CompletedTask; });

    public void EnqueueAsync(string name, Func<Task> start) => _items.Add((name, start));

    /// <summary>Runs every queued item once, in order. A second call is a no-op.</summary>
    public async Task RunAllAsync()
    {
        if (Interlocked.Exchange(ref _ran, 1) == 1) return;
        foreach (var (name, start) in _items)
        {
            try { await start().ConfigureAwait(false); }
            catch (Exception ex)
            {
                // Deferred-init failures used to be swallowed by empty catch
                // blocks in OnStartup; now they are always recorded.
                var message = $"Deferred startup step '{name}' failed: {ex.GetType().Name}: {ex.Message}";
                try { _diagnostics?.Add(DiagnosticsCategories.Service, message); }
                catch (Exception) { /* diagnostics must never break startup */ }
                try { _logger?.LogWarning(ex, "Deferred startup step {Step} failed", name); }
                catch (Exception) { /* logging must never break startup */ }
            }
        }
    }
}
