using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NetworkDiagnostic.GUI.Controls;

/// <summary>
/// Floating mini widget (v2.1.0): a small always-on-top window showing the
/// current monitoring state, average latency and target health without
/// opening the main window. It is a pure display surface — the owning
/// <see cref="Services.FloatingWidgetService"/> pushes values in via
/// <see cref="UpdateStatus"/> on its timer. Drag to move; click (without
/// dragging) asks the host to bring up the main window; ✕ hides the widget
/// (the Settings toggle brings it back).
/// </summary>
public partial class MiniWidgetWindow : Window
{
    private bool _dragged;

    /// <summary>Raised when the user clicks the widget (not a drag).</summary>
    public event EventHandler? Activated2;

    /// <summary>Raised when the user closes the widget via its ✕ button.</summary>
    public event EventHandler? Hidden;

    public MiniWidgetWindow()
    {
        InitializeComponent();
        // Default placement: bottom-right of the primary work area.
        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 16;
        Top = area.Bottom - Height - 16;
    }

    public void UpdateStatus(string state, string latencyText, string targetsText, string health)
    {
        StateText.Text = state;
        LatencyText.Text = latencyText;
        TargetsText.Text = targetsText;
        StatusDot.Fill = new SolidColorBrush(health switch
        {
            "Ok" => System.Windows.Media.Color.FromRgb(0x37, 0xB2, 0x6C),
            "Warning" => System.Windows.Media.Color.FromRgb(0xD9, 0xA1, 0x3B),
            "Down" => System.Windows.Media.Color.FromRgb(0xD9, 0x57, 0x57),
            _ => System.Windows.Media.Color.FromRgb(0x6B, 0x76, 0x88)
        });
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        var before = new System.Windows.Point(Left, Top);
        try { DragMove(); } catch (InvalidOperationException) { /* button was not pressed */ }
        _dragged = Math.Abs(Left - before.X) > 3 || Math.Abs(Top - before.Y) > 3;
    }

    private void OnClick(object sender, MouseButtonEventArgs e)
    {
        if (!_dragged) Activated2?.Invoke(this, EventArgs.Empty);
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        Hide();
        Hidden?.Invoke(this, EventArgs.Empty);
    }
}
