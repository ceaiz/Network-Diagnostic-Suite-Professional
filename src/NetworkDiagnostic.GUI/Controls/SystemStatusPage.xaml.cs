using System.Windows.Controls;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class SystemStatusPage : UserControl
{
    public SystemStatusPage()
    {
        InitializeComponent();
        DataContext = App.GetService<SystemStatusViewModel>();
    }
}
