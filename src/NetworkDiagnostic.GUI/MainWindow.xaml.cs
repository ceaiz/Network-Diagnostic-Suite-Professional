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
    private readonly IUiNotifier _notifier;
    private bool _hideToTrayOnClose;

    public MainWindow(MainViewModel viewModel, ISettingsService settings, IUiNotifier notifier)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _settings = settings;
        _notifier = notifier;
        DataContext = viewModel;
        MaxHeight = SystemParameters.WorkArea.Height + 12;
        StateChanged += (_, _) => { };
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

    /// <summary>
    /// Close (X) hides to tray when enabled — monitoring and the dashboard keep running.
    /// A real exit goes through App.RequestFullExit(), which closes the window with
    /// _hideToTrayOnClose = false so the handle (and taskbar button) is destroyed.
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_hideToTrayOnClose) return;
        if (App.Current is App app && app.ExitStarted) return;
        if (_settings.Current.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            _notifier.SetStatus("Minimized to the tray — use the tray icon → Exit to leave the app.");
        }
    }

    internal void PrepareRealExit() => _hideToTrayOnClose = true;
}
