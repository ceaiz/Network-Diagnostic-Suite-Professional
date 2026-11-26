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

    // ---- Verified update download/install (v2.0.0): two explicit user clicks.
    // Download & verify never launches anything; Install is a separate action
    // that only becomes available after a successful checksum verification. ----
    private UpdateCheckResult? _lastCheck;
    private string? _verifiedInstallerPath;

    [ObservableProperty] private string _releaseNotesText = "";
    [ObservableProperty] private bool _hasReleaseNotes;
    [ObservableProperty] private bool _hasUpdateAvailable;
    [ObservableProperty] private bool _canInstallUpdate;
    [ObservableProperty] private double _updateDownloadProgress;
    [ObservableProperty] private bool _isDownloadingUpdate;

    /// <summary>Downloads the installer for the last reported update and verifies its SHA-256.</summary>
    [RelayCommand]
    private async Task DownloadUpdateAsync()
    {
        if (_lastCheck is not { HasUpdate: true } check || IsDownloadingUpdate) return;
        IsDownloadingUpdate = true;
        CanInstallUpdate = false;
        _verifiedInstallerPath = null;
        UpdateDownloadProgress = 0;
        try
        {
            var progress = new Progress<double>(fraction => UpdateDownloadProgress = fraction * 100);
            var result = await _updates.DownloadAndVerifyAsync(check, progress);
            UpdateStatus = result.Message;
            if (result.Success && result.InstallerPath is not null)
            {
                _verifiedInstallerPath = result.InstallerPath;
                CanInstallUpdate = true;
                UpdateDownloadProgress = 100;
                _notifier.ShowToast(LocalizationService.Get("Str.Vm.About.DownloadedVerifiedToast", "Update downloaded and verified. Use 'Install update' when you are ready."), "Good");
            }
            else
            {
                _notifier.ShowToast(result.Message, "Warning");
            }
        }
        catch (OperationCanceledException)
        {
            UpdateStatus = LocalizationService.Get("Str.Vm.About.DownloadCancelled", "Update download cancelled.");
        }
        finally { IsDownloadingUpdate = false; }
    }

    /// <summary>Launches the previously downloaded + verified installer. Explicit click only.</summary>
    [RelayCommand]
    private void InstallUpdate()
    {
        if (_verifiedInstallerPath is null) return;
        if (UpdateService.LaunchInstaller(_verifiedInstallerPath))
            UpdateStatus = LocalizationService.Get("Str.Vm.About.InstallerLaunched", "Installer launched. Follow the setup wizard to complete the update.");
        else
            _notifier.ShowToast(LocalizationService.Get("Str.Vm.About.LaunchFailedToast", "Could not launch the installer (file missing or blocked)."), "Warning");
    }

#pragma warning disable CA1822 // XAML-bound instance property ({Binding Description}); must stay an instance member.
    public string Description => LocalizationService.Get("Str.Vm.About.Description",
        "A professional Windows desktop application for network diagnostics, monitoring, analytics and reporting.\n\n• Real measurements only — no fabricated data in production mode\n• Unified interactive charts (Line / Area / Bar) with zoom and tooltips\n• 17 real network tools in one hub (ping, traceroute, DNS, WHOIS, SSL, speed test, WiFi analyzer…)\n• Interactive topology with live per-node status and export\n• Structured exports: every run gets its own Exports/Test_…/ folder (JSON · TXT · XLSX)\n• Local web dashboard with live Server-Sent-Events updates — no page reloads\n• System-tray integration with background monitoring and update checks\n• SQLite-backed history with export, import and backup\n• Dark and light themes with runtime switching\n\nScanning features are deliberately bounded to the local /24 subnet and safe concurrency limits. Certificate validation is never bypassed. A failed ICMP probe is not proof that a host is offline.");
#pragma warning restore CA1822

    [RelayCommand]
    private void OpenGitHub()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(GithubUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.About.OpenBrowserFailed", "Could not open the browser: {0}"), ex.Message), "Warning");
        }
    }

    [RelayCommand]
    private async Task CheckForUpdateAsync()
    {
        UpdateStatus = LocalizationService.Get("Str.Vm.About.CheckingUpdates", "Checking GitHub Releases…");
        var result = await _updates.CheckAsync();
        UpdateStatus = result.Message;
        _lastCheck = result;
        // v2.6.0 (item 9): show the release notes BEFORE the user chooses
        // to download/install; empty/missing notes degrade gracefully.
        ReleaseNotesText = string.IsNullOrWhiteSpace(result.ReleaseNotes)
            ? LocalizationService.Get("Str.About.NoReleaseNotes", "No release notes were published for this version.")
            : result.ReleaseNotes.Trim();
        HasReleaseNotes = result.HasUpdate;
        HasUpdateAvailable = result.HasUpdate;
        CanInstallUpdate = false;
        _verifiedInstallerPath = null;
        UpdateDownloadProgress = 0;
        _notifier.ShowToast(result.Message, result.HasUpdate ? "Informational" : "Good");
    }
}
