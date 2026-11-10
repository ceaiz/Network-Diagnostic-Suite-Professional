using System.Collections.Specialized;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class ToolsPage : UserControl
{
    private readonly ToolsViewModel _viewModel;
    private readonly DispatcherTimer _autoScroll = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _pending;
    private bool _subscribed;

    public ToolsPage()
    {
        InitializeComponent();
        _viewModel = App.GetService<ToolsViewModel>();
        DataContext = _viewModel;

        // Hooking our own Loaded/Unloaded cannot leak: the handlers live on this
        // instance, so nothing outside the page holds a reference to it through them.
        // The subscription that would leak is the one to the singleton view model's
        // Output collection (plus the auto-scroll timer tick), so those are attached
        // in OnLoaded and detached in OnUnloaded instead of in the constructor.
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        // A freshly constructed control is never loaded yet, so OnLoaded will run when
        // the page enters the visual tree. Guard the (re)used-instance case anyway.
        if (IsLoaded) OnLoaded(this, new RoutedEventArgs());
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed) return;
        _subscribed = true;
        _viewModel.Output.CollectionChanged += OnOutputChanged;
        _autoScroll.Tick += OnAutoScrollTick;
        // Output may have grown while the page was not loaded; show the current text
        // instead of waiting for the next line.
        if (_viewModel.Output.Count > 0)
            OutputBox.Text = string.Join(Environment.NewLine, _viewModel.Output);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed) return;
        _subscribed = false;
        _autoScroll.Stop();
        _autoScroll.Tick -= OnAutoScrollTick;
        _viewModel.Output.CollectionChanged -= OnOutputChanged;
        _pending = false;
    }

    private void OnAutoScrollTick(object? sender, EventArgs e)
    {
        _autoScroll.Stop();
        if (!_pending) return;
        _pending = false;
        OutputBox.ScrollToEnd();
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
