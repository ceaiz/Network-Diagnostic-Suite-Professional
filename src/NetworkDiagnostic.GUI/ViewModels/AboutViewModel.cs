using CommunityToolkit.Mvvm.ComponentModel;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class AboutViewModel : ObservableObject
{
    [ObservableProperty] private string _productName = "Network Diagnostic Suite Professional";
    [ObservableProperty] private string _version = "1.0.0";
    [ObservableProperty] private string _runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
    [ObservableProperty] private string _operatingSystem = System.Runtime.InteropServices.RuntimeInformation.OSDescription;

    public string Description =>
        "A professional Windows desktop application for network diagnostics, monitoring, analytics and reporting.\n\n" +
        "• Real measurements only — no fabricated data in production mode\n" +
        "• Interactive charts with zoom, pan and export\n" +
        "• SQLite-backed history with export, import and backup\n" +
        "• Reports in PDF, XLSX, CSV, JSON, TXT and HTML\n" +
        "• Dark and light themes with runtime switching\n\n" +
        "Scanning features are deliberately bounded to the local /24 subnet and safe concurrency limits. " +
        "Certificate validation is never bypassed. A failed ICMP probe is not proof that a host is offline.";
}
