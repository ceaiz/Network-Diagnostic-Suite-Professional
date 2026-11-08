using System.Windows.Controls;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class ToolsPage : UserControl
{
    public ToolsPage()
    {
        InitializeComponent();
        DataContext = App.GetService<ToolsViewModel>();
    }
}
