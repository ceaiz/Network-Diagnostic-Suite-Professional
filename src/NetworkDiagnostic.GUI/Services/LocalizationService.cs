using System.Windows;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Desktop GUI localization (v2.0.0): swaps the <c>Themes/Strings.*.xaml</c>
/// resource dictionary at runtime according to <c>AppSettings.GuiLanguage</c>
/// ("fa" = Persian, anything else = English). Strings are consumed through
/// <c>{DynamicResource Str.*}</c> in XAML and through <see cref="Get"/> for
/// code-built text (sidebar titles, quick-run entries). Raises
/// <see cref="LanguageChanged"/> so the shell can flip FlowDirection and
/// rebuild code-built labels.
/// </summary>
public sealed class LocalizationService(Core.Abstractions.ISettingsService settings)
{
    private const string EnSource = "Themes/Strings.en.xaml";
    private const string FaSource = "Themes/Strings.fa.xaml";

    /// <summary>Raised after the active string dictionary has been swapped.</summary>
    public event EventHandler? LanguageChanged;

    /// <summary>The active language code: "fa" or "en".</summary>
    public string CurrentLanguage { get; private set; } = "en";

    /// <summary>True when the active language is right-to-left (Persian).</summary>
    public bool IsRtl => CurrentLanguage == "fa";

    /// <summary>Applies the language stored in settings (startup path).</summary>
    public void ApplyFromSettings() => Apply(settings.Current.GuiLanguage);

    /// <summary>Swaps the string dictionary for <paramref name="language"/> at runtime.</summary>
    public void Apply(string? language)
    {
        CurrentLanguage = string.Equals(language, "fa", StringComparison.OrdinalIgnoreCase) ? "fa" : "en";
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        for (var i = dictionaries.Count - 1; i >= 0; i--)
        {
            var source = dictionaries[i].Source?.OriginalString ?? "";
            if (source.Contains("Strings.en") || source.Contains("Strings.fa"))
                dictionaries.RemoveAt(i);
        }
        dictionaries.Add(new ResourceDictionary
        {
            Source = new Uri(CurrentLanguage == "fa" ? FaSource : EnSource, UriKind.Relative)
        });
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Looks up a localized string by key, falling back to <paramref name="fallback"/>.</summary>
    public static string Get(string key, string fallback) =>
        Application.Current?.TryFindResource(key) as string ?? fallback;
}
