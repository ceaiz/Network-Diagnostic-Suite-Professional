using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class TimelinePage : UserControl
{
    private TimelineViewModel? _viewModel;
    private bool _subscribed;

    public TimelinePage()
    {
        InitializeComponent();
        var vm = App.GetService<TimelineViewModel>();
        DataContext = vm;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        if (IsLoaded)
            OnLoaded(this, new RoutedEventArgs());
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
            return;
        _viewModel = (TimelineViewModel)DataContext;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _subscribed = true;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
            return;
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = null;
        _subscribed = false;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // v2.5 audit fix: SelectedCategory changes now refresh the timeline
        // (they silently did nothing before), and StatusText no longer
        // triggers a refresh — RefreshAsync sets StatusText itself, so the
        // old trigger caused one redundant self-refresh after every run.
        if (e.PropertyName is nameof(TimelineViewModel.SelectedSeverity) or nameof(TimelineViewModel.SelectedCategory))
            Dispatcher.BeginInvoke(() => _ = ((TimelineViewModel)DataContext).RefreshCommand.ExecuteAsync(null));
    }
}
