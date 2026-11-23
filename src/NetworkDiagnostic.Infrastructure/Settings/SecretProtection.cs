using System.Security.Cryptography;
using System.Text;

namespace NetworkDiagnostic.Infrastructure.Settings;

/// <summary>
/// Protects individual secret strings (notification credentials) at rest using
/// Windows DPAPI (<see cref="ProtectedData"/>, CurrentUser scope), so a copied
/// settings.json cannot be read on another machine or by another user.
///
/// Protected values carry a "dpapi:" prefix followed by Base64. Values without
/// the prefix are legacy plain text written before v1.8.0; they are accepted on
/// load and rewritten in protected form by <see cref="JsonSettingsService"/>.
///
/// DPAPI is Windows-only. The WPF app only runs on Windows, so this is the
/// production path; on other platforms (the Linux CI test runs) Protect is a
/// documented pass-through and Unprotect of a protected value yields empty —
/// never a crash and never a silent mis-decryption.
/// </summary>
public static class SecretProtection
{
    private const string Prefix = "dpapi:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NetworkDiagnosticSuiteProfessional/settings/v1");

    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>Optional error hook (v2.2.0): invoked when Unprotect fails, with a
    /// credential-free message. JsonSettingsService / hosts may wire it to an
    /// AppDiagnosticsLog.</summary>
    public static Action<string>? OnError { get; set; }

    /// <summary>Most recent Unprotect failure message (credential-free), or null.</summary>
    public static string? LastError { get; private set; }

    public static bool IsProtected(string? value) =>
        value is not null && value.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>True for a non-empty value stored without protection (pre-v1.8.0 files).</summary>
    public static bool IsLegacyPlaintext(string? value) =>
        !string.IsNullOrEmpty(value) && !IsProtected(value);

    public static string Protect(string? value)
    {
        if (string.IsNullOrEmpty(value) || IsProtected(value)) return value ?? string.Empty;
        if (!OperatingSystem.IsWindows()) return value;
        var cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser);
        return Prefix + Convert.ToBase64String(cipher);
    }

    public static string Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value) || !IsProtected(value)) return value ?? string.Empty;
        if (!OperatingSystem.IsWindows())
        {
            ReportError("A DPAPI-protected secret could not be read on this platform (DPAPI is Windows-only); the credential was treated as empty.");
            return string.Empty;
        }
        try
        {
            var plain = ProtectedData.Unprotect(
                Convert.FromBase64String(value.Substring(Prefix.Length)), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            // Written by another user/machine, or corrupt: behave as "no credential"
            // instead of crashing settings load.
            ReportError($"A DPAPI-protected secret could not be decrypted ({ex.GetType().Name}); it may have been written by another user/machine or be corrupt. The credential was treated as empty.");
            return string.Empty;
        }
    }

    private static void ReportError(string message)
    {
        LastError = message;
        try { OnError?.Invoke(message); } catch { /* hook must never break settings load */ }
    }
}
