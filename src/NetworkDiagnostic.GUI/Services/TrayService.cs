using System.Drawing;
using System.Windows.Forms;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// System-tray integration (notify icon + context menu). The icon is disposed on real
/// exit so no ghost icon survives in the tray; the Windows taskbar button disappears
/// naturally with the window handle, and every background owner (monitoring engine,
/// web dashboard, timer) is stopped by <see cref="App.OnExit"/> before shutdown.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly IUiNotifier _notifier;
    private readonly MonitoringViewModel _monitoring;
    private readonly WebDashboardService _dashboard;
    private ToolStripMenuItem? _startStopItem;
    private ToolStripMenuItem? _dashboardItem;
    private bool _disposed;

    public event Action? ShowRequested;
    public event Action? ExitRequested;

    public TrayService(IUiNotifier notifier, MonitoringViewModel monitoring, WebDashboardService dashboard)
    {
        _notifier = notifier;
        _monitoring = monitoring;
        _dashboard = dashboard;

        var menu = new ContextMenuStrip();
        _startStopItem = new ToolStripMenuItem("Start monitoring", null, (_, _) =>
        {
            _ = Task.Run(async () =>
            {
                if (_monitoring.IsRunning) await _monitoring.StopAsync();
                else await _monitoring.StartCommand.ExecuteAsync(null);
            });
        });
        _dashboardItem = new ToolStripMenuItem("Open web dashboard", null, (_, _) => OpenDashboard());
        var showItem = new ToolStripMenuItem("Open Network Diagnostic Suite", null, (_, _) => ShowRequested?.Invoke());
        var exitItem = new ToolStripMenuItem("Exit", null, (_, _) => ExitRequested?.Invoke());
        menu.Items.AddRange([showItem, _startStopItem, _dashboardItem, new ToolStripSeparator(), exitItem]);

        _icon = new NotifyIcon
        {
            Icon = TryLoadIcon(),
            Text = "Network Diagnostic Suite Professional",
            Visible = true,
            ContextMenuStrip = menu
        };
        _icon.DoubleClick += (_, _) => ShowRequested?.Invoke();

        _monitoring.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MonitoringViewModel.IsRunning) or nameof(MonitoringViewModel.State))
                _ = App.Current.Dispatcher.InvokeAsync(UpdateMenuLabels);
        };
        _dashboard.StateChanged += (_, _) => _ = App.Current.Dispatcher.InvokeAsync(UpdateMenuLabels);
        UpdateMenuLabels();
    }

    public bool IsVisible => _icon.Visible && !_disposed;

    private void UpdateMenuLabels()
    {
        if (_startStopItem is not null)
            _startStopItem.Text = _monitoring.IsRunning ? "Stop monitoring" : "Start monitoring";
        if (_dashboardItem is not null)
            _dashboardItem.Text = _dashboard.IsRunning ? "Open web dashboard (running)" : "Web dashboard (stopped)";
    }

    private void OpenDashboard()
    {
        if (!_dashboard.IsRunning)
        {
            _ = _dashboard.StartAsync();
            _notifier.ShowToast("Web dashboard is starting…", "Informational");
        }
        WebDashboardService.OpenInBrowser(_dashboard.BrowserUrl);
    }

    private static Icon? TryLoadIcon()
    {
        try
        {
            // Single-file publishes have an empty Assembly.Location (IL3000),
            // so resolve the executable path from the process itself; the
            // apphost exe carries the embedded application icon.
            // v2.4.0 (Phase 0/3): the old Assembly.Location fallback was
            // removed — Environment.ProcessPath covers every supported
            // layout on .NET 10, and the fallback tripped IL3000 as an
            // error in single-file publishes.
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                return Icon.ExtractAssociatedIcon(exe);
            return SystemIcons.Application;
        }
        catch (Exception)
        {
            return SystemIcons.Application;
        }
    }

    public void ShowBalloon(string title, string message)
    {
        if (_disposed) return;
        _icon.BalloonTipTitle = title;
        _icon.BalloonTipText = message;
        _icon.ShowBalloonTip(4000);
    }

    public void Hide()
    {
        if (_disposed) return;
        _icon.Visible = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose(); // removes the tray icon immediately — no ghost icon after exit
        _startStopItem = null;
        _dashboardItem = null;
    }
}
