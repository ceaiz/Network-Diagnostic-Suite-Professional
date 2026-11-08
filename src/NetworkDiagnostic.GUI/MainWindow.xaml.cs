using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly ISettingsService _settings;
    private readonly TrayService _tray;
    private bool _realCloseRequested;

    public MainWindow(MainViewModel viewModel, ISettingsService settings, TrayService tray)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _settings = settings;
        _tray = tray;
        DataContext = viewModel;
        MaxHeight = SystemParameters.WorkArea.Height + 12;

        // Tray integration: Open shows the window, Exit really closes the app.
        _tray.OpenRequested += ShowFromTray;
        _tray.ExitRequested += RequestRealClose;
        if (_settings.Current.ShowTrayIcon && !_tray.IsCreated) _tray.Create();
    }

    private void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Focus();
    }

    private void RequestRealClose()
    {
        _realCloseRequested = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Hide to tray instead of exiting: background monitoring and the web dashboard
        // keep running; a real exit goes through the tray menu (or disabled setting).
        if (!_realCloseRequested && _settings.Current.ShowTrayIcon && _settings.Current.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            _tray.ShowBalloon("Still running",
                "The app keeps monitoring in the background. Use the tray icon to reopen or exit.",
                isError: false);
            return;
        }

        _tray.OpenRequested -= ShowFromTray;
        _tray.ExitRequested -= RequestRealClose;
        base.OnClosing(e);
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        // Minimize-to-tray is deliberately NOT automatic; only the close button hides the window.
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { ToggleMaximize(); return; }
        // Defer the drag so the click-up that may start a move is not swallowed by the chrome.
        e.Handled = true;
        _dragReady = true;
    }

    private void TitleBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => _dragReady = false;

    private void TitleBar_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragReady || e.LeftButton != MouseButtonState.Pressed) { _dragReady = false; return; }
        if (WindowState == WindowState.Maximized)
        {
            var mouseX = e.GetPosition(this).X;
            ToggleMaximize();
            Left = Math.Max(0, mouseX - Width / 2);
        }
        _dragReady = false;
        try { DragMove(); } catch (InvalidOperationException) { }
    }

    private bool _dragReady;

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
