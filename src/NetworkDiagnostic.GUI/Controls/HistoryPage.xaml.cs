using System.Windows.Controls;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class HistoryPage : UserControl
{
    public HistoryPage()
    {
        InitializeComponent();
        DataContext = App.GetService<HistoryViewModel>();
    }
}
