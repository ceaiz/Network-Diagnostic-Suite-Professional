using System.Windows;
using System.Windows.Input;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        MaxHeight = SystemParameters.WorkArea.Height + 12;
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
