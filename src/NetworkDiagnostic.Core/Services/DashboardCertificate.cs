using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace NetworkDiagnostic.Core.Services;

/// <summary>Self-signed certificate for the HTTPS web dashboard (v2.2.0).
/// Generation is cross-platform; binding it to a port on Windows is an OS
/// step (netsh http add sslcert) — see <see cref="BuildNetshCommands"/>.</summary>
public static class DashboardCertificate
{
    public const string PfxFileName = "dashboard-cert.pfx";
    public const string ThumbprintFileName = "dashboard-cert.txt";

    // Fixed application id for the http.sys binding (any stable GUID; it only
    // identifies the binding's owner to http.sys).
    private const string AppId = "{7c3d9a51-2b4e-4f6a-9d1c-5e8a0b3f7d42}";

    public static string? FindThumbprint(string dataDirectory)
    {
        try
        {
            var txt = Path.Combine(dataDirectory, ThumbprintFileName);
            if (File.Exists(txt))
            {
                var t = File.ReadAllText(txt).Trim();
                if (t.Length > 0) return t;
            }
            var pfx = Path.Combine(dataDirectory, PfxFileName);
            if (File.Exists(pfx))
            {
                using var cert = X509CertificateLoader.LoadPkcs12FromFile(pfx, string.Empty);
                return cert.Thumbprint;
            }
        }
        catch { /* missing/corrupt -> null */ }
        return null;
    }

    /// <summary>Ensures a valid self-signed PFX exists in <paramref name="dataDirectory"/>,
    /// regenerating when missing, expired (or near expiry), corrupt, or when the
    /// persisted thumbprint does not match the PFX.</summary>
    public static (string Thumbprint, string PfxPath) EnsureCertificate(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        Directory.CreateDirectory(dataDirectory);
        var pfxPath = Path.Combine(dataDirectory, PfxFileName);
        var txtPath = Path.Combine(dataDirectory, ThumbprintFileName);

        if (File.Exists(pfxPath))
        {
            try
            {
                using var existing = X509CertificateLoader.LoadPkcs12FromFile(pfxPath, string.Empty);
                var stored = File.Exists(txtPath) ? File.ReadAllText(txtPath).Trim() : null;
                if (existing.HasPrivateKey
                    && existing.NotAfter > DateTime.UtcNow.AddDays(30)
                    && existing.NotBefore <= DateTime.UtcNow.AddDays(1)
                    && (stored is null || string.Equals(stored, existing.Thumbprint, StringComparison.OrdinalIgnoreCase)))
                {
                    if (stored is null) File.WriteAllText(txtPath, existing.Thumbprint);
                    return (existing.Thumbprint, pfxPath);
                }
            }
            catch { /* corrupt/unreadable -> regenerate below */ }
        }

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=NetworkDiagnostic Dashboard", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        san.AddIpAddress(IPAddress.IPv6Loopback);
        try { var machine = Environment.MachineName; if (!string.IsNullOrWhiteSpace(machine)) san.AddDnsName(machine); } catch { }
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        var eku = new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }; // serverAuth
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(eku, false));

        var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        using var cert = request.CreateSelfSigned(notBefore, notBefore.AddYears(5).AddDays(1));

        // NOTE: the PFX is exported WITHOUT a password. That is acceptable only
        // because the file lives in the app-data directory (per-user, ACL'd by
        // the OS like settings.json); it must never be copied to a shared location.
        var bytes = cert.Export(X509ContentType.Pfx, string.Empty);
        File.WriteAllBytes(pfxPath, bytes);
        File.WriteAllText(txtPath, cert.Thumbprint);
        return (cert.Thumbprint, pfxPath);
    }

    /// <summary>Exact netsh commands to bind (entry 0) and unbind (entry 1)
    /// the certificate to a port on Windows.</summary>
    public static string[] BuildNetshCommands(string thumbprint, int port)
    {
        var hash = (thumbprint ?? string.Empty).Replace(" ", string.Empty).Trim();
        return
        [
            $"netsh http add sslcert ipport=0.0.0.0:{port} certhash={hash} appid={AppId}",
            $"netsh http delete sslcert ipport=0.0.0.0:{port}"
        ];
    }
}
