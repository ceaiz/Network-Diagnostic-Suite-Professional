using System.Windows;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// System tray integration (WinForms NotifyIcon hosted inside the WPF app).
/// Keeps the app alive in the notification area when the window is closed,
/// raises balloon notifications for monitoring alerts, and provides the
/// Open / Exit context menu. The tray icon uses the executable's embedded icon.
/// </summary>
public sealed class TrayService : IDisposable
{
    private System.Windows.Forms.NotifyIcon? _icon;
    private readonly MonitoringEngine _monitor;
    private readonly ISettingsService _settings;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? ExitRequested;

    public TrayService(MonitoringEngine monitor, ISettingsService settings)
    {
        _monitor = monitor;
        _settings = settings;
        _monitor.AlertRaised += OnAlert;
    }

    public bool IsCreated => _icon is not null;

    public void Create()
    {
        if (_icon is not null) return;
        _icon = new System.Windows.Forms.NotifyIcon
        {
            Text = "Network Diagnostic Suite Professional",
            Visible = true
        };
        try
        {
            if (Environment.ProcessPath is { } exe && System.Drawing.Icon.ExtractAssociatedIcon(exe) is { } ico)
                _icon.Icon = ico;
        }
        catch { /* default blank icon is acceptable */ }

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => OpenRequested?.Invoke());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitRequested?.Invoke());
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => OpenRequested?.Invoke();
    }

    public void ShowBalloon(string title, string message, bool isError)
    {
        if (_icon is null) return;
        try
        {
            _icon.BalloonTipTitle = title;
            _icon.BalloonTipText = message;
            _icon.BalloonTipIcon = isError
                ? System.Windows.Forms.ToolTipIcon.Error
                : System.Windows.Forms.ToolTipIcon.Warning;
            _icon.ShowBalloonTip(4000);
        }
        catch { /* balloons can fail when notifications are disabled OS-side */ }
    }

    /// <summary>Alerts become tray balloons only while the main window is hidden or minimized.</summary>
    private void OnAlert(object? sender, NetworkEvent e)
    {
        if (e.Severity < EventSeverity.Warning) return;
        var window = Application.Current?.MainWindow;
        var windowVisible = window is { IsVisible: true, WindowState: not WindowState.Minimized };
        if (windowVisible || !_settings.Current.BackgroundMonitoring) return;
        ShowBalloon($"Network {e.CategoryName.ToLowerInvariant()} alert", e.Message, e.Severity == EventSeverity.Critical);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _monitor.AlertRaised -= OnAlert;
        if (_icon is not null)
        {
            _icon.Visible = false;
            _icon.Dispose();
            _icon = null;
        }
    }
}
