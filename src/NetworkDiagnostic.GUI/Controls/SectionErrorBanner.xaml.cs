using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NetworkDiagnostic.GUI.Controls;

/// <summary>
/// v2.7.1 (item 9): reusable in-section error banner. Visible only while
/// <see cref="Message"/> carries a failure; the copy button runs
/// <see cref="CopyCommand"/> (the section view-model's diagnostics-bundle
/// copy). Blank silent pages are henceforth a bug, not a state.
/// </summary>
public partial class SectionErrorBanner : UserControl
{
    public SectionErrorBanner() => InitializeComponent();

    /// <summary>The failure text to show; null/empty collapses the banner.</summary>
    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message), typeof(string), typeof(SectionErrorBanner),
        new PropertyMetadata(null, OnMessageChanged));

    /// <summary>Command for the "copy diagnostics" action.</summary>
    public static readonly DependencyProperty CopyCommandProperty = DependencyProperty.Register(
        nameof(CopyCommand), typeof(ICommand), typeof(SectionErrorBanner), new PropertyMetadata(null));

    public string? Message
    {
        get => (string?)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public ICommand? CopyCommand
    {
        get => (ICommand?)GetValue(CopyCommandProperty);
        set => SetValue(CopyCommandProperty, value);
    }

    private static void OnMessageChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SectionErrorBanner banner)
            banner.Visibility = string.IsNullOrWhiteSpace(e.NewValue as string)
                ? Visibility.Collapsed
                : Visibility.Visible;
    }
}
