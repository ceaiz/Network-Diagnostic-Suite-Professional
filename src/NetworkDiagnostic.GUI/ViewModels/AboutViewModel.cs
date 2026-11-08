using System.IO;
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
        _version = UpdateService.CurrentVersion;
    }

    [ObservableProperty] private string _productName = "Network Diagnostic Suite Professional";
    [ObservableProperty] private string _version;
    [ObservableProperty] private string _runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
    [ObservableProperty] private string _operatingSystem = System.Runtime.InteropServices.RuntimeInformation.OSDescription;
    [ObservableProperty] private string _updateStatus = "";
    [ObservableProperty] private bool _updateBusy;

    public string LogDirectory { get; } = OutputPaths.ResolveLogDirectory();
    public string UpdateRepository => _updates.Repository;

    public string Description =>
        "A professional Windows desktop application for network diagnostics, monitoring, analytics and reporting.\n\n" +
        "• Real measurements only — no fabricated data in production mode\n" +
        "• Interactive charts with zoom, pan and export\n" +
        "• SQLite-backed history with two-test comparison, export, import and backup\n" +
        "• Reports in HTML, XLSX, CSV, JSON and TXT\n" +
        "• Advanced DNS lookup, subnet calculator, Wi-Fi analyzer, IP geolocation\n" +
        "• System tray, background monitoring with quality-drop notifications\n" +
        "• Local web dashboard (browser view of live status)\n" +
        "• Dark and light themes with runtime switching\n\n" +
        "Scanning features are deliberately bounded to the local /24 subnet and safe concurrency limits. " +
        "Certificate validation is never bypassed. A failed ICMP probe is not proof that a host is offline.";

    [RelayCommand]
    private async Task CheckForUpdateAsync()
    {
        if (UpdateBusy) return;
        UpdateBusy = true;
        UpdateStatus = "Checking GitHub Releases…";
        try
        {
            var result = await _updates.CheckAsync();
            UpdateStatus = result.StatusText;
            if (result.Checked && result.HasUpdate && !string.IsNullOrWhiteSpace(result.ReleaseUrl))
            {
                _notifier.ShowToast($"Update available: {result.LatestVersion}", "Informational");
                UpdateService.OpenReleasePage(result.ReleaseUrl);
            }
            else if (result.Checked)
            {
                _notifier.ShowToast("You are on the latest version.", "Good");
            }
        }
        finally { UpdateBusy = false; }
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(LogDirectory) { UseShellExecute = true });
        }
        catch (Exception ex) { _notifier.ShowToast("Could not open the log folder: " + ex.Message, "Warning"); }
    }
}
