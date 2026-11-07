using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class TimelinePage : UserControl
{
    public TimelinePage()
    {
        InitializeComponent();
        var vm = App.GetService<TimelineViewModel>();
        DataContext = vm;
        vm.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TimelineViewModel.StatusText) or nameof(TimelineViewModel.SelectedSeverity))
            Dispatcher.BeginInvoke(() => _ = ((TimelineViewModel)DataContext).RefreshCommand.ExecuteAsync(null));
    }
}
