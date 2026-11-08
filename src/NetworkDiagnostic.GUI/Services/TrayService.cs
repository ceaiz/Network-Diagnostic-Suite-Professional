using System.Drawing;
using System.Windows;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Monitoring;
using WinForms = System.Windows.Forms;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// System tray integration (v1.2.0): a tray icon with a context menu, minimize/close to tray
/// and balloon notifications for monitoring alerts while the main window is hidden.
/// Implemented with Windows Forms <see cref="WinForms.NotifyIcon"/> interop.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly ISettingsService _settings;
    private readonly UiNotifier _notifier;
    private readonly Func<MonitoringState> _monitorState;
    private readonly Action _startStopMonitor;
    private WinForms.NotifyIcon? _icon;
    private WinForms.ContextMenuStrip? _menu;
    private WinForms.ToolStripMenuItem? _monitorItem;
    private bool _hintShown;
    private bool _reallyExit;

    public TrayService(ISettingsService settings, UiNotifier notifier, Func<MonitoringState> monitorState, Action startStopMonitor)
    {
        _settings = settings;
        _notifier = notifier;
        _monitorState = monitorState;
        _startStopMonitor = startStopMonitor;
    }

    public bool IsWindowHidden { get; private set; }

    public void Initialize(Window window)
    {
        try
        {
            var exeIcon = Environment.ProcessPath is { } path ? Icon.ExtractAssociatedIcon(path) : null;
            _icon = new WinForms.NotifyIcon
            {
                Text = "Network Diagnostic Suite Professional",
                Icon = exeIcon ?? SystemIcons.Shield,
                Visible = true
            };
            _menu = new WinForms.ContextMenuStrip();
            _monitorItem = new WinForms.ToolStripMenuItem("Start monitoring", null, (_, _) => _startStopMonitor());
            _menu.Items.Add(new WinForms.ToolStripMenuItem("Open", null, (_, _) => ShowWindow()));
            _menu.Items.Add(_monitorItem);
            _menu.Items.Add(new WinForms.ToolStripSeparator());
            _menu.Items.Add(new WinForms.ToolStripMenuItem("Exit", null, (_, _) =>
            {
                _reallyExit = true;
                Application.Current.Dispatcher.Invoke(() => Application.Current.MainWindow?.Close());
            }));
            _icon.ContextMenuStrip = _menu;
            _icon.DoubleClick += (_, _) => ShowWindow();

            window.StateChanged += (_, _) =>
            {
                var minimizeToTray = _settings.Current.MinimizeToTray;
                if (minimizeToTray && window.WindowState == WindowState.Minimized) HideWindow();
            };
            window.Closing += (_, e) =>
            {
                if (_reallyExit || !_settings.Current.CloseToTray) return;
                e.Cancel = true;
                HideWindow();
            };
            Application.Current.Exit += (_, _) => Dispose();
        }
        catch (Exception)
        {
            // Tray integration must never break startup; the app works fine without it.
            _icon = null;
        }
    }

    public void HideWindow()
    {
        var window = Application.Current.MainWindow;
        if (window is null) return;
        window.Hide();
        IsWindowHidden = true;
        if (!_hintShown)
        {
            _hintShown = true;
            ShowBalloon("Still running in the background", "Monitoring continues. Double-click the tray icon to reopen.");
        }
    }

    public void ShowWindow()
    {
        var window = Application.Current.MainWindow;
        if (window is null) return;
        window.Show();
        window.WindowState = WindowState.Normal;
        window.Activate();
        IsWindowHidden = false;
    }

    /// <summary>Shows a balloon for monitoring alerts — only while the window is hidden.</summary>
    public void AlertBalloon(string title, string message)
    {
        if (!IsWindowHidden || !_settings.Current.ShowAlertBalloons) return;
        ShowBalloon(title, message);
    }

    private void ShowBalloon(string title, string message)
    {
        try
        {
            if (_icon is null) return;
            _icon.BalloonTipTitle = title;
            _icon.BalloonTipText = message;
            _icon.ShowBalloonTip(4000);
        }
        catch (InvalidOperationException) { }
    }

    /// <summary>Refreshes the tray menu label from the monitoring engine state.</summary>
    public void RefreshMonitorLabel()
    {
        if (_monitorItem is null || _icon is null) return;
        var state = _monitorState();
        _monitorItem.Text = state == MonitoringState.Running ? "Stop monitoring" : "Start monitoring";
        _icon.Text = state == MonitoringState.Running
            ? "Network Diagnostic Suite — monitoring active"
            : "Network Diagnostic Suite Professional";
    }

    public void Dispose()
    {
        try
        {
            if (_icon is not null) { _icon.Visible = false; _icon.Dispose(); _icon = null; }
            _menu?.Dispose();
        }
        catch (Exception) { }
    }
}
