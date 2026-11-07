using System.Windows;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>Swaps the color dictionary at runtime and persists the choice through settings.</summary>
public sealed class ThemeService(Core.Abstractions.ISettingsService settings)
{
    private const string DarkSource = "Themes/Colors.Dark.xaml";
    private const string LightSource = "Themes/Colors.Light.xaml";

    /// <summary>Raised after a theme was applied so chart hosts and other code-rendered
    /// surfaces (ScottPlot plots, StatCard stripes) can repaint with the new palette.</summary>
    public static event EventHandler<string>? ThemeChanged;

    public string CurrentTheme { get; private set; } = "Dark";

    public void ApplyFromSettings()
    {
        var theme = settings.Current.Theme;
        ApplyTheme(string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark");
    }

    public void ApplyTheme(string themeName)
    {
        var source = themeName == "Light" ? LightSource : DarkSource;
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var colors = dictionaries.FirstOrDefault(d => d.Source is not null &&
            (d.Source.OriginalString.Contains("Colors.Dark") || d.Source.OriginalString.Contains("Colors.Light")));
        // Replacing the whole dictionary instance (instead of mutating .Source on the same
        // instance) is what reliably invalidates every realized DynamicResource reference.
        // Mutating Source leaves already-evaluated lookups stale until the element is
        // re-rendered by interaction — the "text invisible until clicked" bug.
        var fresh = new ResourceDictionary { Source = new Uri(source, UriKind.Relative) };
        var index = colors is null ? -1 : dictionaries.IndexOf(colors);
        if (index >= 0)
            dictionaries[index] = fresh;
        else
            dictionaries.Insert(0, fresh);
        CurrentTheme = themeName;
        var current = settings.Current;
        if (!string.Equals(current.Theme, themeName, StringComparison.OrdinalIgnoreCase))
        {
            current.Theme = themeName;
            settings.Save(current);
        }
        ThemeChanged?.Invoke(this, themeName);
        NetworkDiagnostic.Visualization.PlotTheme.Apply(themeName);
    }

    public void Toggle() => ApplyTheme(CurrentTheme == "Dark" ? "Light" : "Dark");
}

/// <summary>MessageBox and file-dialog wrappers so view models never touch UI classes directly.</summary>
public sealed class DialogService
{
    public void Information(string message, string title = "Information") =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public void Warning(string message, string title = "Warning") =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    public void Error(string message, string title = "Error") =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    public bool Confirm(string message, string title = "Please confirm") =>
        MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public string? PickOpenFile(string filter, string title = "Open file")
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter, Title = title };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickSaveFile(string filter, string fileName, string title = "Save file")
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = filter, FileName = fileName, Title = title };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickFolder(string title = "Select folder")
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
