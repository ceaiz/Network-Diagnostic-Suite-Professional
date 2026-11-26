using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Search;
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

    // v2.7.0 (Phase 2): health-bar refresh — a few seconds at Normal
    // priority; evaluation is a cheap in-memory scoring pass. Started in
    // OnLoaded alongside the dashboard timer and stopped on Closed (the
    // window outlives hide-to-tray cycles, so Loaded-guarded start +
    // Closed stop is the correct lifetime pair).
    private readonly DispatcherTimer _healthTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(4) };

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
        _healthTimer.Tick += (_, _) => _viewModel.RefreshNetworkHealth();
        _healthTimer.Start();
        _viewModel.RefreshNetworkHealth();
        Closed += (_, _) =>
        {
            _healthTimer.Stop();
            _dashboardStatusTimer.Stop();
        };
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

    // ---- Ctrl+K command palette ----
    // v2.0.0 shipped this overlay as a navigation-only quick-run. v2.7.0
    // (§2.4) makes it the full command palette: the action list and the
    // filtering are the pure Core model (CommandPalette — navigation to
    // every page plus the shell commands that really exist: theme toggle,
    // language switch, monitoring start/stop, and the Tools page's tools);
    // this class only resolves localized titles and executes the chosen
    // action against the real services. Ctrl+K is handled in
    // OnPreviewKeyDown below — the chord only, so normal typing in text
    // boxes is never hijacked (Ctrl+K is not a text-input chord, and no
    // other binding in the shell uses it).
    private sealed record QuickRunEntry(string Label, string Category, PaletteAction Action);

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
        var pages = _viewModel.NavigationItems
            .Select(item => new PalettePage(item.Index,
                "Str.Nav." + item.Title.Replace(" ", ""), item.Title))
            .ToList();
        var actions = new List<PaletteAction>(CommandPalette.BuildActions(pages));
        try
        {
            var tools = App.GetService<ToolsViewModel>();
            foreach (var tool in tools.Tools)
                actions.Add(CommandPalette.ForTool(tool.Name, toolsNavIndex: 3));
        }
        catch (InvalidOperationException) { }
        return [.. actions.Select(action => new QuickRunEntry(
            ResolvePaletteTitle(action), ResolvePaletteCategory(action.Category), action))];
    }

    private static string ResolvePaletteTitle(PaletteAction action)
    {
        if (action.Kind == PaletteActionKind.OpenTool)
            return string.Format(System.Globalization.CultureInfo.CurrentCulture,
                LocalizationService.Get("Str.Palette.ToolPrefix", "Tool: {0}"), action.Payload);
        return LocalizationService.Get(action.TitleKey, action.FallbackTitle);
    }

    private static string ResolvePaletteCategory(PaletteCategory category) => category switch
    {
        PaletteCategory.Commands => LocalizationService.Get("Str.Palette.CategoryCommands", "Commands"),
        PaletteCategory.Tools => LocalizationService.Get("Str.Palette.CategoryTools", "Tools"),
        _ => LocalizationService.Get("Str.Palette.CategoryPages", "Pages")
    };

    private void ApplyQuickRunFilter(string filter)
    {
        var matches = CommandPalette.Filter(_quickRunEntries, entry => entry.Label, filter);
        QuickRunList.ItemsSource = matches;
        if (matches.Count > 0) QuickRunList.SelectedIndex = 0;
    }

    /// <summary>Executes one palette action against the real shell
    /// services. Every target already exists in the app — the palette adds
    /// no feature of its own.</summary>
    private void ExecutePaletteAction(PaletteAction action)
    {
        try
        {
            switch (action.Kind)
            {
                case PaletteActionKind.Navigate:
                    _viewModel.NavigateTo(action.NavIndex);
                    break;
                case PaletteActionKind.ToggleTheme:
                    App.GetService<ThemeService>().ToggleTheme();
                    break;
                case PaletteActionKind.SwitchLanguage:
                {
                    var localization = App.GetService<LocalizationService>();
                    var next = localization.CurrentLanguage == "fa" ? "en" : "fa";
                    localization.Apply(next);
                    // Persist like ThemeService.ToggleTheme persists the
                    // theme: mutate the current settings and save through
                    // the one settings path.
                    var current = _settings.Current;
                    if (!string.Equals(current.GuiLanguage, next, StringComparison.Ordinal))
                    {
                        current.GuiLanguage = next;
                        _settings.Save(current);
                    }
                    break;
                }
                case PaletteActionKind.StartMonitoring:
                {
                    var monitoring = App.GetService<MonitoringViewModel>();
                    if (monitoring.StartCommand.CanExecute(null))
                        _ = monitoring.StartCommand.ExecuteAsync(null);
                    break;
                }
                case PaletteActionKind.StopMonitoring:
                {
                    var monitoring = App.GetService<MonitoringViewModel>();
                    if (monitoring.StopCommand.CanExecute(null))
                        _ = monitoring.StopCommand.ExecuteAsync(null);
                    break;
                }
                case PaletteActionKind.OpenTool:
                {
                    var tools = App.GetService<ToolsViewModel>();
                    _viewModel.NavigateTo(action.NavIndex);
                    var tool = tools.Tools.FirstOrDefault(t =>
                        string.Equals(t.Name, action.Payload, StringComparison.Ordinal));
                    if (tool is not null) tools.SelectedTool = tool;
                    break;
                }
            }
        }
        catch (InvalidOperationException) { /* a service unavailable at design time must not break the shell */ }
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

    /// <summary>Single-click runs the row too (§2.4: mouse click works):
    /// a click on the already-selected row executes it; a click on another
    /// row just selects it (the default ListBox behaviour).</summary>
    private void QuickRunList_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var item = ItemsControl.ContainerFromElement(QuickRunList, e.OriginalSource as DependencyObject) as ListBoxItem;
        if (item is { IsSelected: true }) RunSelectedQuickEntry();
    }

    private void RunSelectedQuickEntry()
    {
        if (QuickRunList.SelectedItem is QuickRunEntry entry)
        {
            QuickRunPopup.IsOpen = false;
            ExecutePaletteAction(entry.Action);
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
