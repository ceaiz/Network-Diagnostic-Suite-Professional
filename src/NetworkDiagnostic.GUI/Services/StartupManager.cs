using Microsoft.Win32;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Per-user "start with Windows" registration under HKCU\...\Run. No admin rights are needed
/// and a missing executable value simply means the feature is off.
/// </summary>
public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "NetworkDiagnosticSuiteProfessional";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(ValueName) is string;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Toggles autostart. Returns false when registration failed (e.g. policy restrictions).</summary>
    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (!enabled)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                return true;
            }
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;
            key.SetValue(ValueName, $"\"{exe}\"");
            return true;
        }
        catch
        {
            return false;
        }
    }
}
