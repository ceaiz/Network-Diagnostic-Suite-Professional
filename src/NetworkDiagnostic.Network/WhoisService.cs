using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NetworkDiagnostic.Network;

/// <summary>Structured result of a WHOIS lookup.</summary>
public sealed record WhoisResult(
    string Query, string Server, bool Success, string? Registrar, string? CreationDate, string? ExpirationDate,
    IReadOnlyList<string> NameServers, string RawText, string? Error);

/// <summary>
/// WHOIS client over TCP/43. Queries IANA first, then follows the registrar referral
/// (one level) exactly like the classic whois tool. Read-only, timeout-bounded and hardened:
/// queries are validated (letters/digits/hyphen/dot plus IDN, no control characters) and the
/// referral host is checked for hostname syntax and must never be a private/loopback address.
/// </summary>
public sealed class WhoisService
{
    public static async Task<WhoisResult> QueryAsync(string domain, int timeoutMs = 8000, CancellationToken ct = default)
    {
        domain = domain.Trim().TrimEnd('.');
        var queryCheck = ValidateQuery(domain);
        if (!queryCheck.Valid)
            return new WhoisResult(domain, "", false, null, null, null, [], "", queryCheck.Error);

        try
        {
            var (ianaText, ianaServer) = await QueryServerAsync("whois.iana.org", domain, timeoutMs, ct);
            var referral = FindReferral(ianaText);
            if (string.IsNullOrEmpty(referral) || referral.Equals("whois.iana.org", StringComparison.OrdinalIgnoreCase))
                return Build(domain, "whois.iana.org", ianaText, null);

            if (!IsAllowedReferralHost(referral))
            {
                var result = Build(domain, "whois.iana.org", ianaText, null);
                return result with { Error = $"Referral to '{referral}' was rejected (unsafe target); IANA data is shown instead." };
            }

            var (registrarText, actualServer) = await QueryServerAsync(referral, domain, timeoutMs, ct);
            return Build(domain, actualServer, registrarText, ianaText);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // caller cancellation is not a failed lookup (v2.5 audit)
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException
            or TaskCanceledException or InvalidOperationException)
        {
            return new WhoisResult(domain, "", false, null, null, null, [], "", "WHOIS lookup failed: " + ex.Message);
        }
    }

    /// <summary>Only letters, digits, hyphen and dot (plus IDN, normalized via <see cref="IdnMapping"/>)
    /// are allowed; control characters, whitespace and everything else are rejected.</summary>
    public static (bool Valid, string Error) ValidateQuery(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return (false, "Enter a single domain name, e.g. example.com.");
        var value = query.Trim().TrimEnd('.');
        if (value.Length is 0 or > 253)
            return (false, "The domain name length is invalid (1-253 characters).");
        foreach (var ch in value)
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
                return (false, "The domain name contains characters that are not allowed.");
        string ascii;
        try
        {
            ascii = new IdnMapping().GetAscii(value).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return (false, "The domain name is not a valid IDN/hostname.");
        }
        if (!System.Text.RegularExpressions.Regex.IsMatch(ascii, "^[a-z0-9.-]+$"))
            return (false, "Only letters, digits, hyphen and dot are allowed in a domain name.");
        if (!ascii.Contains('.'))
            return (false, "Enter a full domain name including the TLD, e.g. example.com.");
        if (ascii.StartsWith('-') || ascii.EndsWith('-') || ascii.Contains(".."))
            return (false, "The domain name format is invalid.");
        return (true, string.Empty);
    }

    /// <summary>A referral target must be a real DNS hostname (never an IP literal, and in
    /// particular never a loopback/private address) before this client connects to it.</summary>
    public static bool IsAllowedReferralHost(string? host)
    {
        var value = host?.Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(value) || value.Length > 253) return false;
        if (Uri.CheckHostName(value) != UriHostNameType.Dns) return false;
        if (!value.Contains('.')) return false;
        if (IPAddress.TryParse(value, out var ip))
        {
            // Referrals must be hostnames; an IP literal is never acceptable (loopback/private guard).
            if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return false;
            if (ip.AddressFamily == AddressFamily.InterNetwork &&
                (IsPrivateIpv4(ip.GetAddressBytes()) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.None))) return false;
            return false; // still an IP literal: reject regardless of range
        }
        return true;
    }

    private static bool IsPrivateIpv4(byte[] b) =>
        b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)
        || (b[0] == 169 && b[1] == 254) || b[0] == 127 || b[0] == 0;

    private static WhoisResult Build(string query, string server, string text, string? ianaText)
    {
        var registrar = FindField(text, "Registrar:", "registrar:");
        var created = FindField(text, "Creation Date:", "created:", "Registered on:");
        var expires = FindField(text, "Registry Expiry Date:", "Expiration Date:", "expiry date:", "paid-till:");
        var nameServers = text.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("Name Server:", StringComparison.OrdinalIgnoreCase) || l.StartsWith("nserver:", StringComparison.OrdinalIgnoreCase))
            .Select(l => string.Join(' ', l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1)).Trim())
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
        var notFound = text.Contains("No match", StringComparison.OrdinalIgnoreCase)
            || text.Contains("NOT FOUND", StringComparison.OrdinalIgnoreCase)
            || text.Contains("No entries found", StringComparison.OrdinalIgnoreCase);
        return new WhoisResult(query, server, !notFound && text.Length > 0, registrar, created, expires,
            nameServers, text, notFound ? "No records found for this domain." : null);
    }

    private static string? FindReferral(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("refer:", StringComparison.OrdinalIgnoreCase))
                return trimmed["refer:".Length..].Trim();
            if (trimmed.StartsWith("whois:", StringComparison.OrdinalIgnoreCase))
                return trimmed["whois:".Length..].Trim();
            if (trimmed.StartsWith("Registrar WHOIS Server:", StringComparison.OrdinalIgnoreCase))
                return trimmed["Registrar WHOIS Server:".Length..].Trim();
        }
        return null;
    }

    private static string? FindField(string text, params string[] labels)
    {
        foreach (var line in text.Split('\n'))
        {
            foreach (var label in labels)
            {
                if (line.StartsWith(label, StringComparison.OrdinalIgnoreCase))
                    return line[label.Length..].Trim();
            }
        }
        return null;
    }

    private static async Task<(string Text, string Server)> QueryServerAsync(string server, string query, int timeoutMs, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(server, 43, ct).AsTask().WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct);
        using var stream = tcp.GetStream();
        var request = Encoding.ASCII.GetBytes(query + "\r\n");
        await stream.WriteAsync(request, ct);

        var buffer = new MemoryStream();
        var chunk = new byte[8192];
        var deadline = TimeSpan.FromMilliseconds(timeoutMs);
        while (true)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), ct).AsTask().WaitAsync(deadline, ct);
            if (read == 0) break;
            buffer.Write(chunk, 0, read);
            if (buffer.Length > 512 * 1024) break; // safety bound
        }
        return (Encoding.UTF8.GetString(buffer.ToArray()), server);
    }
}
