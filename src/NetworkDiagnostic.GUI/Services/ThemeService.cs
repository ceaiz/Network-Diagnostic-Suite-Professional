using System.Windows;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Runtime theme switching (v2.0.0): swaps the <c>Themes/Colors.Dark.xaml</c> /
/// <c>Themes/Colors.Light.xaml</c> dictionary in the merged application resources.
/// Both dictionaries define the identical key set and every brush reference in the
/// app is a DynamicResource, so the swap recolours the whole UI without a restart.
/// The choice persists in <c>AppSettings.Theme</c> ("Dark" default; anything else
/// falls back to Dark, matching the pre-2.0 behaviour for unknown values).
/// </summary>
public sealed class ThemeService(Core.Abstractions.ISettingsService settings)
{
    private const string DarkSource = "Themes/Colors.Dark.xaml";
    private const string LightSource = "Themes/Colors.Light.xaml";

    /// <summary>The active theme name: "Dark" or "Light".</summary>
    public string CurrentTheme { get; private set; } = "Dark";

    /// <summary>Raised after a runtime theme swap.</summary>
    public event EventHandler? ThemeChanged;

    /// <summary>Applies the theme stored in settings (startup path).</summary>
    public void ApplyFromSettings() => ApplyTheme(settings.Current.Theme, persist: false);

    /// <summary>Applies <paramref name="themeName"/> ("Light" selects the light theme; anything else Dark).</summary>
    public void ApplyTheme(string themeName) => ApplyTheme(themeName, persist: true);

    /// <summary>Flips Dark ↔ Light and persists the choice.</summary>
    public void ToggleTheme() => ApplyTheme(CurrentTheme == "Dark" ? "Light" : "Dark", persist: true);

    private void ApplyTheme(string? themeName, bool persist)
    {
        CurrentTheme = string.Equals(themeName, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        for (var i = dictionaries.Count - 1; i >= 0; i--)
        {
            var source = dictionaries[i].Source?.OriginalString ?? "";
            if (source.Contains("Colors.Dark") || source.Contains("Colors.Light"))
                dictionaries.RemoveAt(i);
        }
        dictionaries.Insert(0, new ResourceDictionary
        {
            Source = new Uri(CurrentTheme == "Light" ? LightSource : DarkSource, UriKind.Relative)
        });
        // v2.7.0 (Phase 2, Chunk E1): PlotTheme.Apply had NO caller before
        // this — PlotTheme.IsDark stayed at its initial value forever, so
        // code-rendered charts (ScottPlot hosts, route map) never followed a
        // runtime theme switch and only looked right in the dark theme.
        // Push every swap (startup included) into PlotTheme; its
        // ThemeChanged event repaints the subscribed chart hosts.
        Visualization.PlotTheme.Apply(CurrentTheme);
        if (persist)
        {
            var current = settings.Current;
            if (!string.Equals(current.Theme, CurrentTheme, StringComparison.Ordinal))
            {
                current.Theme = CurrentTheme;
                settings.Save(current);
            }
        }
        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>MessageBox and file-dialog wrappers so view models never touch UI classes directly.</summary>
public sealed class DialogService
{
    public static void Information(string message, string title = "Information") =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public static void Warning(string message, string title = "Warning") =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    public static void Error(string message, string title = "Error") =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    public static bool Confirm(string message, string title = "Please confirm") =>
        MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    /// <summary>Copies text to the clipboard (v2.6.0: packet-details copy in
    /// the Traffic Inspector goes through here so view models stay UI-free).</summary>
    public static void SetClipboardText(string text) => System.Windows.Clipboard.SetText(text);

    public static string? PickOpenFile(string filter, string title = "Open file")
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter, Title = title };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public static string? PickSaveFile(string filter, string fileName, string title = "Save file")
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = filter, FileName = fileName, Title = title };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <summary>Modal password prompt (v1.9.0) built in code so view models stay
    /// UI-free. Returns null when the user cancels or leaves the field empty.</summary>
    public static string? PromptPassword(string title, string prompt)
    {
        var box = new System.Windows.Controls.PasswordBox { Margin = new Thickness(0, 6, 0, 0) };
        var window = new Window
        {
            Title = title,
            Width = 360,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Content = new System.Windows.Controls.StackPanel
            {
                Margin = new Thickness(14),
                Children =
                {
                    new System.Windows.Controls.TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap },
                    box
                }
            }
        };
        if (Application.Current?.MainWindow is { } owner) window.Owner = owner;
        string? result = null;
        var buttons = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        var ok = new System.Windows.Controls.Button { Content = "OK", Width = 80, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new System.Windows.Controls.Button { Content = "Cancel", Width = 80, IsCancel = true };
        ok.Click += (_, _) => { result = box.Password.Length > 0 ? box.Password : null; window.DialogResult = true; };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        ((System.Windows.Controls.StackPanel)window.Content).Children.Add(buttons);
        return window.ShowDialog() == true ? result : null;
    }

    public static string? PickFolder(string title = "Select folder")
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = title,
            CheckFileExists = false,
            CheckPathExists = true,
            FileName = "Select this folder",
            Filter = "Folders|*.none"
        };
        if (dialog.ShowDialog() != true) return null;
        var path = System.IO.Path.GetDirectoryName(dialog.FileName);
        return string.IsNullOrEmpty(path) ? null : path;
    }
}
