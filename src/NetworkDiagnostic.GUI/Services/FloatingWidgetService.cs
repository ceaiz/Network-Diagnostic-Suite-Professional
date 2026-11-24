using System.Windows.Threading;
using NetworkDiagnostic.GUI.Controls;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Monitoring;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Floating mini widget host (v2.1.0): owns the
/// <see cref="MiniWidgetWindow"/> and refreshes it every 2 s from the
/// monitoring view model (state, average latency, availability) and the
/// multi-target monitor's snapshots (target health rollup). Show/Hide are
/// idempotent; the Settings toggle and startup path drive it.
/// </summary>
public sealed class FloatingWidgetService : IDisposable
{
    private readonly MonitoringViewModel _monitoring;
    private readonly MultiTargetMonitor _multiTarget;
    private readonly DispatcherTimer _timer;
    private MiniWidgetWindow? _window;
    private bool _disposed;

    /// <summary>Raised when the user clicks the widget: bring the main window forward.</summary>
    public event EventHandler? ShowMainWindowRequested;

    public FloatingWidgetService(MonitoringViewModel monitoring, MultiTargetMonitor multiTarget)
    {
        _monitoring = monitoring;
        _multiTarget = multiTarget;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => Refresh();
    }

    public bool IsVisible => _window is { IsVisible: true };

    public void Show()
    {
        if (_window is null)
        {
            _window = new MiniWidgetWindow();
            _window.Activated2 += (_, _) => ShowMainWindowRequested?.Invoke(this, EventArgs.Empty);
            // v2.5 audit fix: when the window hides itself (its own close
            // affordance), stop the refresh timer too — previously the 2 s
            // timer kept refreshing a hidden window for the whole session.
            _window.Hidden += (_, _) => Hide();
        }
        Refresh();
        _window.Show();
        _timer.Start();
    }

    /// <summary>Stops the refresh timer and closes the widget window (v2.5
    /// audit fix: the service previously had no disposal path at all).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        if (_window is not null)
        {
            _window.Close();
            _window = null;
        }
        GC.SuppressFinalize(this);
    }

    public void Hide()
    {
        _timer.Stop();
        _window?.Hide();
    }

    private void Refresh()
    {
        if (_window is null) return;
        var snapshots = _multiTarget.Snapshots;
        string targetsText;
        string health;
        if (snapshots.Count == 0)
        {
            targetsText = LocalizationService.Get("Str.Widget.TargetsNone", "Targets —");
            health = _monitoring.IsRunning ? "Ok" : "Unknown";
        }
        else
        {
            var down = snapshots.Count(s => s.Status == TargetStatus.Down);
            var warn = snapshots.Count(s => s.Status == TargetStatus.Warning);
            targetsText = string.Format(CultureInfo.CurrentCulture, 
                LocalizationService.Get("Str.Widget.TargetsUp", "Targets {0}/{1} up"),
                snapshots.Count - down, snapshots.Count);
            health = down > 0 ? "Down" : warn > 0 ? "Warning" : "Ok";
        }
        var latency = _monitoring.SampleCount > 0
            ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Widget.Latency", "Latency {0} ms · {1}% up"),
                _monitoring.AvgLatency.ToString("F0", CultureInfo.CurrentCulture), _monitoring.AvailabilityPercent.ToString("F1", CultureInfo.CurrentCulture))
            : LocalizationService.Get("Str.Widget.LatencyNone", "Latency —");
        // The engine state arrives as an English enum name; map it through the
        // widget dictionary so the widget follows the GUI language (v2.2.0).
        var stateText = _monitoring.State switch
        {
            "Running" => LocalizationService.Get("Str.Widget.Running", "Running"),
            "Paused" => LocalizationService.Get("Str.Widget.Paused", "Paused"),
            "Stopped" => LocalizationService.Get("Str.Widget.Stopped", "Stopped"),
            _ => _monitoring.State
        };
        _window.UpdateStatus(stateText, latency, targetsText, health);
    }
}
