using System.Windows.Controls;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class MonitoringPage : UserControl
{
    private readonly MonitoringViewModel _viewModel;

    public MonitoringPage()
    {
        InitializeComponent();
        _viewModel = App.GetService<MonitoringViewModel>();
        DataContext = _viewModel;
        var dispatcher = Dispatcher;
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MonitoringViewModel.SampleCount) or nameof(MonitoringViewModel.State))
                dispatcher.BeginInvoke(RenderCharts);
        };
    }

    private void RenderCharts()
    {
        // The page is a singleton now, but during window teardown the plot controls can be
        // detached while a background sample arrives — never let chart rendering crash the run.
        try
        {
            if (!IsLoaded) return;
            var vm = _viewModel;
            var latency = vm.LatencySeries.Snapshot();
            LatencyChart.SetTimeSeries("Internet latency (ms)", "ms", [("Latency", latency.Values)]);
            var loss = vm.LossSeries.Snapshot();
            LossChart.SetTimeSeries("Packet loss (%)", "%", [("Loss", loss.Values)], 0, 100);
            var jitter = vm.JitterSeries.Snapshot();
            JitterChart.SetTimeSeries("Jitter (ms)", "ms", [("Jitter", jitter.Values)]);
            var dns = vm.DnsSeries.Snapshot();
            DnsChart.SetTimeSeries("DNS response (ms)", "ms", [("DNS", dns.Values)]);
            var http = vm.HttpSeries.Snapshot();
            HttpChart.SetTimeSeries("HTTP response (ms)", "ms", [("HTTP", http.Values)]);
        }
        catch (Exception)
        {
            // A failed render is non-fatal: the next sample will redraw.
        }
    }
}
