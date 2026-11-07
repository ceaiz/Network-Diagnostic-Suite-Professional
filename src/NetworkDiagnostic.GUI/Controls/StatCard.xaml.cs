using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NetworkDiagnostic.GUI.Controls;

public sealed record StatItem(string Title, string Value, string Status, string? Detail = null)
{
    public string StatusColor => Status switch
    {
        "Good" => "#37B26C",
        "Warning" => "#D9A13B",
        "Critical" => "#D95757",
        "Info" => "#5B9BD5",
        _ => "#93A5BC"
    };
}

/// <summary>Dashboard statistic card: title, big value, status stripe and optional detail line.</summary>
public partial class StatCard : UserControl
{
    public StatCard()
    {
        InitializeComponent();
        Root.DataContext = this;
        Services.ThemeService.ThemeChanged += OnThemeChanged;
        Unloaded += (_, _) => Services.ThemeService.ThemeChanged -= OnThemeChanged;
        Loaded += (_, _) => ApplyStatus();
    }

    private void OnThemeChanged(object? sender, string theme) => ApplyStatus();

    private void ApplyStatus()
    {
        Stripe.Fill = StripeBrush;
        StatusBadge.Foreground = StripeBrush;
    }

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(StatCard), new PropertyMetadata(""));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(string), typeof(StatCard), new PropertyMetadata("—"));

    public static readonly DependencyProperty StatusProperty = DependencyProperty.Register(
        nameof(Status), typeof(string), typeof(StatCard), new PropertyMetadata("Neutral"));

    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(
        nameof(Detail), typeof(string), typeof(StatCard), new PropertyMetadata(""));

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string Status { get => (string)GetValue(StatusProperty); set => SetValue(StatusProperty, value); }
    public string Detail { get => (string)GetValue(DetailProperty); set => SetValue(DetailProperty, value); }

    private System.Windows.Media.Brush StripeBrush => Status switch
    {
        "Good" => FindResource("Brush.Good") as System.Windows.Media.Brush ?? Brushes.Gray,
        "Warning" => FindResource("Brush.Warning") as System.Windows.Media.Brush ?? Brushes.Orange,
        "Critical" => FindResource("Brush.Critical") as System.Windows.Media.Brush ?? Brushes.Red,
        "Info" => FindResource("Brush.Info") as System.Windows.Media.Brush ?? Brushes.SteelBlue,
        _ => FindResource("Brush.TextSecondary") as System.Windows.Media.Brush ?? Brushes.Gray
    };

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == StatusProperty)
        {
            Stripe.Fill = StripeBrush;
            StatusBadge.Text = Status switch
            {
                "Good" => "● OK",
                "Warning" => "● Warning",
                "Critical" => "● Critical",
                "Info" => "● Info",
                _ => "—"
            };
            StatusBadge.Foreground = StripeBrush;
        }
    }
}
