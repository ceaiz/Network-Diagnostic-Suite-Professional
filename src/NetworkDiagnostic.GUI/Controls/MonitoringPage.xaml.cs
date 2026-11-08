using System.Windows.Controls;
using System.Windows.Threading;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Visualization.Controls;

namespace NetworkDiagnostic.GUI.Controls;

public partial class MonitoringPage : UserControl
{
    private readonly MonitoringViewModel _viewModel;
    private readonly DispatcherTimer _refreshTimer;
    private bool _dirty;

    public MonitoringPage()
    {
        InitializeComponent();
        _viewModel = App.GetService<MonitoringViewModel>();
        DataContext = _viewModel;

        // Samples arrive faster than we want to redraw. Mark dirty on every sample and
        // re-render at most twice per second from the dispatcher timer — real-time display
        // without the UI freezing on every event.
        _viewModel.PropertyChanged += (_, _) => _dirty = true;
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _refreshTimer.Tick += (_, _) =>
        {
            if (!_dirty) return;
            _dirty = false;
            RenderCharts();
        };
        _refreshTimer.Start();
    }

    private void RenderCharts()
    {
        var vm = _viewModel;
        var latency = vm.LatencySeries.Snapshot();
        LatencyChart.SetTimeSeries("Internet latency (ms)", "ms",
            [new TimeSeries("Latency", ToPoints(latency))]);
        var loss = vm.LossSeries.Snapshot();
        LossChart.SetTimeSeries("Packet loss (%)", "%",
            [new TimeSeries("Loss", ToPoints(loss))], 0, 100);
        var jitter = vm.JitterSeries.Snapshot();
        JitterChart.SetTimeSeries("Jitter (ms)", "ms",
            [new TimeSeries("Jitter", ToPoints(jitter))]);
        var dns = vm.DnsSeries.Snapshot();
        DnsChart.SetTimeSeries("DNS response (ms)", "ms",
            [new TimeSeries("DNS", ToPoints(dns))]);
        var http = vm.HttpSeries.Snapshot();
        HttpChart.SetTimeSeries("HTTP response (ms)", "ms",
            [new TimeSeries("HTTP", ToPoints(http))]);
    }

    private static IReadOnlyList<TimePoint> ToPoints((DateTimeOffset[] Times, double[] Values) snapshot)
    {
        var points = new List<TimePoint>(snapshot.Times.Length);
        for (var i = 0; i < snapshot.Times.Length; i++)
            points.Add(new TimePoint(snapshot.Times[i], snapshot.Values[i]));
        return points;
    }
}
