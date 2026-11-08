using System.Collections.Specialized;
using System.Text;
using System.Windows.Controls;
using System.Windows.Threading;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class ToolsPage : UserControl
{
    private readonly ToolsViewModel _viewModel;
    private readonly DispatcherTimer _autoScroll = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _pending;

    public ToolsPage()
    {
        InitializeComponent();
        _viewModel = App.GetService<ToolsViewModel>();
        DataContext = _viewModel;
        _viewModel.Output.CollectionChanged += OnOutputChanged;
        _autoScroll.Tick += (_, _) =>
        {
            _autoScroll.Stop();
            if (!_pending) return;
            _pending = false;
            OutputBox.ScrollToEnd();
        };
    }

    private void OnOutputChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Rebuilding the text for every line is fine for bounded tool outputs and keeps
        // the TextBox in sync without a converter/binding round-trip.
        OutputBox.Text = string.Join(Environment.NewLine, _viewModel.Output);
        if (!_autoScroll.IsEnabled) _autoScroll.Start();
        _pending = true;
    }
}
