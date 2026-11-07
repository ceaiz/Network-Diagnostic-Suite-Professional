using System.Windows.Controls;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class ReportsPage : UserControl
{
    public ReportsPage()
    {
        InitializeComponent();
        var vm = App.GetService<ReportsViewModel>();
        DataContext = vm;
        _ = vm.LoadSessionsAsync();
    }
}
