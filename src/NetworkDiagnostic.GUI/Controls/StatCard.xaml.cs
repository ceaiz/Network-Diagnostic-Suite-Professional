using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NetworkDiagnostic.GUI.Controls;

public sealed record StatItem(string Title, string Value, string Status, string? Detail = null,
    System.Collections.Generic.IReadOnlyList<double>? Spark = null)
{
    public string StatusColor => Status switch
    {
        "Good" => "#37B26C",
        "Warning" => "#D9A13B",
        "Critical" => "#E26666",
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

    /// <summary>Optional sparkline samples (v2.0.0 dashboard refresh); null/empty hides the sparkline.</summary>
    public static readonly DependencyProperty SparkPointsProperty = DependencyProperty.Register(
        nameof(SparkPoints), typeof(System.Collections.Generic.IEnumerable<double>), typeof(StatCard),
        new PropertyMetadata(null));

    public System.Collections.Generic.IEnumerable<double>? SparkPoints
    {
        get => (System.Collections.Generic.IEnumerable<double>?)GetValue(SparkPointsProperty);
        set => SetValue(SparkPointsProperty, value);
    }

    private void RedrawSparkline()
    {
        var values = SparkPoints?.ToList() ?? [];
        Spark.Visibility = values.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        if (values.Count < 2) return;
        var min = values.Min(); var max = values.Max();
        var range = Math.Max(max - min, 0.001);
        var points = new PointCollection();
        for (var i = 0; i < values.Count; i++)
        {
            var x = i * (SparkCanvas.Width - 4) / (values.Count - 1) + 2;
            var y = SparkCanvas.Height - 3 - (values[i] - min) / range * (SparkCanvas.Height - 6);
            points.Add(new System.Windows.Point(x, y));
        }
        Spark.Points = points;
        Spark.Stroke = StripeBrush;
    }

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
        if (e.Property == SparkPointsProperty) RedrawSparkline();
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
            RedrawSparkline();
        }
    }
}
