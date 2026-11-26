using System.Windows.Controls;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class SettingsPage : UserControl
{
    private readonly SettingsViewModel _viewModel;

    public SettingsPage()
    {
        InitializeComponent();
        _viewModel = App.GetService<SettingsViewModel>();
        DataContext = _viewModel;
    }

    // PasswordBox cannot bind its Password property, so the
    // SNMP community strings are synced in code-behind (v2.0.0).
    private bool _syncingSecret;

    private void SnmpCommunity_Loaded(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is PasswordBox { DataContext: SnmpDeviceEdit edit } box)
        {
            _syncingSecret = true;
            box.Password = edit.Community;
            _syncingSecret = false;
        }
    }

    private void SnmpCommunity_PasswordChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (_syncingSecret) return;
        if (sender is PasswordBox { DataContext: SnmpDeviceEdit edit } box)
            edit.Community = box.Password;
    }
}
