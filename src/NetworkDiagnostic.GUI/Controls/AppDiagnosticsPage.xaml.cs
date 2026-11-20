using System.Windows.Controls;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class AppDiagnosticsPage : UserControl
{
    public AppDiagnosticsPage()
    {
        InitializeComponent();
        DataContext = App.GetService<AppDiagnosticsViewModel>();
    }
}
