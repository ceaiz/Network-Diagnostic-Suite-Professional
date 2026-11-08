using System.Windows;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>The app ships with a single dark theme. This service only makes sure the dark color
/// dictionary is active; any theme value left over in old settings files is ignored.</summary>
public sealed class ThemeService(Core.Abstractions.ISettingsService settings)
{
    private const string DarkSource = "Themes/Colors.Dark.xaml";

    public string CurrentTheme { get; } = "Dark";

    public void ApplyFromSettings() => ApplyDarkTheme();

    public void ApplyTheme(string themeName) => ApplyDarkTheme();

    private void ApplyDarkTheme()
    {
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var colors = dictionaries.FirstOrDefault(d => d.Source is not null &&
            d.Source.OriginalString.Contains("Colors.Dark"));
        if (colors is null)
            dictionaries.Insert(0, new ResourceDictionary { Source = new Uri(DarkSource, UriKind.Relative) });
        var current = settings.Current;
        if (!string.Equals(current.Theme, "Dark", StringComparison.OrdinalIgnoreCase))
        {
            current.Theme = "Dark";
            settings.Save(current);
        }
    }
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
