using System.IO;
using NetworkDiagnostic.Core.Abstractions;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>Central resolution of user-facing output folders (reports, logs).</summary>
public static class OutputPaths
{
    public static string ResolveReportDirectory(ISettingsService settings)
    {
        var configured = settings.Current.ReportDirectory;
        if (string.IsNullOrWhiteSpace(configured) || configured == "reports")
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NetworkDiagnosticReports");
        return Path.IsPathRooted(configured)
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), configured);
    }

    public static string ResolveLogDirectory()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "NetworkDiagnosticSuiteProfessional", "logs");
    }
}
