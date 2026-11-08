using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.GUI.Services;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class AboutViewModel : ObservableObject
{
    private readonly UpdateService _updates;
    private readonly IUiNotifier _notifier;

    public AboutViewModel(UpdateService updates, IUiNotifier notifier)
    {
        _updates = updates;
        _notifier = notifier;
    }

    [ObservableProperty] private string _productName = "Network Diagnostic Suite Professional";
    [ObservableProperty] private string _version = UpdateService.CurrentVersion;
    [ObservableProperty] private string _runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
    [ObservableProperty] private string _operatingSystem = System.Runtime.InteropServices.RuntimeInformation.OSDescription;
    [ObservableProperty] private string _developer = "Amir Reza Jafari";
    [ObservableProperty] private string _githubUrl = UpdateService.RepoUrl;
    [ObservableProperty] private string _updateStatus = "";

    public string Description =>
        "A professional Windows desktop application for network diagnostics, monitoring, analytics and reporting.\n\n" +
        "• Real measurements only — no fabricated data in production mode\n" +
        "• Unified interactive charts (Line / Area / Bar) with zoom and tooltips\n" +
        "• 17 real network tools in one hub (ping, traceroute, DNS, WHOIS, SSL, speed test, WiFi analyzer…)\n" +
        "• Interactive topology with live per-node status and export\n" +
        "• Structured exports: every run gets its own Exports/Test_…/ folder (JSON · TXT · XLSX)\n" +
        "• Local web dashboard with live Server-Sent-Events updates — no page reloads\n" +
        "• System-tray integration with background monitoring and update checks\n" +
        "• SQLite-backed history with export, import and backup\n" +
        "• Dark and light themes with runtime switching\n\n" +
        "Scanning features are deliberately bounded to the local /24 subnet and safe concurrency limits. " +
        "Certificate validation is never bypassed. A failed ICMP probe is not proof that a host is offline.";

    [RelayCommand]
    private void OpenGitHub()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(GithubUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _notifier.ShowToast("Could not open the browser: " + ex.Message, "Warning");
        }
    }

    [RelayCommand]
    private async Task CheckForUpdateAsync()
    {
        UpdateStatus = "Checking GitHub Releases…";
        var result = await _updates.CheckAsync();
        UpdateStatus = result.Message;
        _notifier.ShowToast(result.Message, result.HasUpdate ? "Informational" : "Good");
        if (result.HasUpdate)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(result.ReleaseUrl) { UseShellExecute = true });
            }
            catch (Exception) { }
        }
    }
}
