using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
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

    private readonly DispatcherTimer _dashboardStatusTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    public MainWindow(MainViewModel viewModel, ISettingsService settings, IUiNotifier notifier)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _settings = settings;
        _notifier = notifier;
        DataContext = viewModel;
        MaxHeight = SystemParameters.WorkArea.Height + 12;
        StateChanged += (_, _) => { };
        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private bool _loadedOnce;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        TryApplyMicaBackdrop();
        ApplyFlowDirection();
        RefreshDashboardStatus();
        // v2.5 audit fix: Loaded can fire again after a hide-to-tray/show
        // cycle; the subscriptions below must be attached exactly once.
        if (_loadedOnce) return;
        _loadedOnce = true;
        try
        {
            var localization = App.GetService<LocalizationService>();
            localization.LanguageChanged += (_, _) => ApplyFlowDirection();
        }
        catch (InvalidOperationException) { /* localization is optional at design time */ }
        _dashboardStatusTimer.Tick += (_, _) => RefreshDashboardStatus();
        _dashboardStatusTimer.Start();
    }

    private void RefreshDashboardStatus()
    {
        try
        {
            var dashboard = App.GetService<WebDashboardService>();
            _viewModel.RefreshDashboardState(dashboard.IsRunning, dashboard.Url);
        }
        catch (InvalidOperationException) { }
    }

    private void ApplyFlowDirection()
    {
        try
        {
            var localization = App.GetService<LocalizationService>();
            FlowDirection = localization.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
            _viewModel.RefreshLocalizedTitles();
        }
        catch (InvalidOperationException) { }
    }

    // ---- Mica backdrop (v2.0.0): best-effort Windows 11 polish. Any failure
    // (older Windows, no DWM) silently keeps the solid theme background. ----
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void TryApplyMicaBackdrop()
    {
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return; // Windows 11+
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            const int dwmwaSystemBackdropType = 38; // DWMWA_SYSTEMBACKDROP_TYPE
            const int dwmsbtMainWindow = 2;         // DWMSBT_MAINWINDOW (Mica)
            var backdrop = dwmsbtMainWindow;
            _ = DwmSetWindowAttribute(hwnd, dwmwaSystemBackdropType, ref backdrop, sizeof(int));
        }
        catch (Exception) { /* Mica is cosmetic only — fall back silently. */ }
    }

    private void ThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        try { App.GetService<ThemeService>().ToggleTheme(); }
        catch (InvalidOperationException) { }
    }

    private void CollapseSidebar_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.SidebarExpanded = !_viewModel.SidebarExpanded;
        SidebarColumn.Width = new GridLength(_viewModel.SidebarExpanded ? 238 : 64);
    }

    private void GlobalSearchResults_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is ViewModels.GlobalSearchResultRow row)
            _viewModel.OpenGlobalSearchResultCommand.Execute(row);
    }

    // ---- Ctrl+K quick-run overlay ----
    private sealed record QuickRunEntry(string Label, Action Run);

    private List<QuickRunEntry> _quickRunEntries = [];

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.K && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            OpenQuickRun();
        }
        else if (e.Key == Key.Escape && QuickRunPopup.IsOpen)
        {
            QuickRunPopup.IsOpen = false;
            e.Handled = true;
        }
    }

    private void OpenQuickRun()
    {
        _quickRunEntries = BuildQuickRunEntries();
        QuickRunFilter.Text = "";
        ApplyQuickRunFilter("");
        QuickRunPopup.PlacementTarget = this;
        QuickRunPopup.IsOpen = true;
        QuickRunFilter.Focus();
    }

    private List<QuickRunEntry> BuildQuickRunEntries()
    {
        var entries = new List<QuickRunEntry>();
        foreach (var item in _viewModel.NavigationItems)
        {
            var index = item.Index;
            entries.Add(new QuickRunEntry(item.DisplayTitle, () => _viewModel.NavigateTo(index)));
        }
        try
        {
            var tools = App.GetService<ToolsViewModel>();
            foreach (var tool in tools.Tools)
            {
                var captured = tool;
                entries.Add(new QuickRunEntry($"Tool: {tool.Name}", () =>
                {
                    _viewModel.NavigateTo(4);
                    tools.SelectedTool = captured;
                }));
            }
        }
        catch (InvalidOperationException) { }
        return entries;
    }

    private void ApplyQuickRunFilter(string filter)
    {
        var matches = _quickRunEntries
            .Where(en => string.IsNullOrWhiteSpace(filter)
                || en.Label.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        QuickRunList.ItemsSource = matches;
        if (matches.Count > 0) QuickRunList.SelectedIndex = 0;
    }

    private void QuickRunFilter_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
        ApplyQuickRunFilter(QuickRunFilter.Text);

    private void QuickRunFilter_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            QuickRunPopup.IsOpen = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            RunSelectedQuickEntry();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && QuickRunList.Items.Count > 0)
        {
            QuickRunList.SelectedIndex = Math.Min(QuickRunList.SelectedIndex + 1, QuickRunList.Items.Count - 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && QuickRunList.Items.Count > 0)
        {
            QuickRunList.SelectedIndex = Math.Max(QuickRunList.SelectedIndex - 1, 0);
            e.Handled = true;
        }
    }

    private void QuickRunList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => RunSelectedQuickEntry();

    private void RunSelectedQuickEntry()
    {
        if (QuickRunList.SelectedItem is QuickRunEntry entry)
        {
            QuickRunPopup.IsOpen = false;
            entry.Run();
        }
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
